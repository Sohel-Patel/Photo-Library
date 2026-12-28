using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Setup;
using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Setup;

/// <summary>The names of the fields that can show an error message (the setup page puts each message under its field).</summary>
public static class SetupFields
{
    public const string Path = "path";
    public const string UserName = "userName";
    public const string Password = "password";
    public const string PasswordAgain = "passwordAgain";
    public const string MaxStorageGb = "maxStorageGb";
    public const string ServerName = "serverName";

    /// <summary>A problem that belongs to no field (the server cannot be reached, it did not come back).</summary>
    public const string General = "general";
}

/// <summary>What <see cref="SetupWizard.LoadAsync"/> found.</summary>
public enum WizardLoad
{
    Ready,

    /// <summary>Setup is already done (or the chosen folder already holds a library): the person should log in.</summary>
    AlreadyDone,

    Failed,
}

/// <summary>What happened when the person pressed "Next" (or "Use this folder", or "Finish").</summary>
public enum WizardMove
{
    /// <summary>Still on the same step: there is a message to read.</summary>
    Stay,

    /// <summary>On the next step.</summary>
    Moved,

    /// <summary>The wizard is over: the server has an account already. Go to the login page.</summary>
    GoToLogin,
}

/// <summary>
/// The setup wizard: five steps (storage folder, admin account, storage limit, server name, done).
/// All the rules are here, in plain C#, so they can be tested without a browser; the pages only show the state.
/// The pages listen to <see cref="Changed"/> and draw again.
/// </summary>
public sealed class SetupWizard(SetupClient client, ServerInfoState serverInfo, AuthSession session, TimeProvider time)
{
    public const int StorageStep = 1;
    public const int AdminStep = 2;
    public const int LimitStep = 3;
    public const int NameStep = 4;
    public const int DoneStep = 5;
    public const int StepCount = 5;

    /// <summary>After the storage folder is chosen, the server restarts. How long we wait for it.</summary>
    public static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(60);

    /// <summary>How often we ask the restarting server whether it is back.</summary>
    public static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(1);

    private readonly Dictionary<string, string> _errors = [];
    private string _folderPath = "";

    // True from the moment the server made the admin account (before the login that follows) until the end.
    private bool _accountCreated;

    /// <summary>Raised whenever something the page shows has changed.</summary>
    public event Action? Changed;

    // ----- Where we are -----

    public int Step { get; private set; } = StorageStep;

    public bool Loading { get; private set; } = true;

    /// <summary>Why the wizard could not start (for example, the server cannot be reached). Null when it started.</summary>
    public string? LoadError { get; private set; }

    public bool Busy { get; private set; }

    /// <summary>What the server is doing for us, for example "Preparing the storage folder...". Null when idle.</summary>
    public string? BusyMessage { get; private set; }

    /// <summary>The message for a field (see <see cref="SetupFields"/>), or null.</summary>
    public string? ErrorFor(string field) => _errors.GetValueOrDefault(field);

    // ----- Step 1: storage folder -----

    /// <summary>True when the folder is already set (config file, Docker, or chosen in this wizard): it cannot be changed here.</summary>
    public bool StorageFixed { get; private set; }

    public IReadOnlyList<DriveResponse> Drives { get; private set; } = [];

    /// <summary>The folder in the text box. Typing a new one removes the old check and the tick.</summary>
    public string FolderPath
    {
        get => _folderPath;
        set
        {
            if (_folderPath != value)
            {
                _folderPath = value;
                Report = null;
                ConfirmWarnings = false;
            }
        }
    }

    /// <summary>The server's check of <see cref="FolderPath"/>, or null if it was not checked yet.</summary>
    public FolderCheckResponse? Report { get; private set; }

    /// <summary>"Use this folder anyway": the person read the warnings.</summary>
    public bool ConfirmWarnings { get; set; }

    public bool CanUseFolder => Report is { CanUse: true } && (!Report.NeedsConfirmation || ConfirmWarnings);

    /// <summary>The size of the disk that holds the storage folder, if known.</summary>
    public long? StorageTotalBytes => Report?.TotalBytes;

    public long? StorageFreeBytes => Report?.FreeBytes;

    // ----- Step 2: admin account -----

    public string UserName { get; set; } = "";

    public string Password { get; set; } = "";

    public string PasswordAgain { get; set; } = "";

    /// <summary>The shortest password the server accepts (the server decides).</summary>
    public int MinPasswordLength { get; private set; } = 8;

    // ----- Step 3: storage limit -----

    /// <summary>A limit set in the config file. It is shown and cannot be changed here.</summary>
    public int? FixedMaxStorageGb { get; private set; }

    public bool LimitEnabled { get; set; }

    /// <summary>The limit as typed (a number of GB).</summary>
    public string LimitGbText { get; set; } = "";

    // ----- Step 4: server name -----

    public string ServerName { get; set; } = "";

    // ----- Step 5: done -----

    /// <summary>How this browser is named in the admin's device list.</summary>
    public string DeviceName { get; set; } = DeviceNames.Unknown;

    /// <summary>The admin account that was created (spaces removed).</summary>
    public string AdminName { get; private set; } = "";

    /// <summary>The name the server has now.</summary>
    public string FinalServerName { get; private set; } = "";

    /// <summary>Where the phone opens the server. Null if the server could not tell.</summary>
    public PhoneAddressesResponse? PhoneAddresses { get; private set; }

    /// <summary>The admin's first recovery code (task 4.10), shown once on the last page. Null when the server sent none.</summary>
    public string? RecoveryCode { get; private set; }

    /// <summary>The box "I have written the code down" on the last page.</summary>
    public bool RecoveryCodeWrittenDown { get; set; }

    /// <summary>The buttons of the last page work only after the code was written down (owner's answer Q5).</summary>
    public bool CanLeaveDoneStep => RecoveryCode is null || RecoveryCodeWrittenDown;

    /// <summary>The last page is left: the code is never shown again.</summary>
    public void ForgetRecoveryCode() => RecoveryCode = null;

    /// <summary>Set when the account was made but logging in did not work: the page then offers the login page.</summary>
    public string? LoginProblem { get; private set; }

    // ----- Start -----

    /// <summary>Asks the server where setup stands and fills the first step.</summary>
    public async Task<WizardLoad> LoadAsync(CancellationToken cancellationToken)
    {
        if (_accountCreated)
        {
            // The account is made. Logging in makes Blazor build the page again, and the new page asks us to load while
            // the login is still going on. The server would now say "setup is done" and the page would jump to the home
            // page, skipping the last step. There is nothing left to load: the wizard only has to show its last step.
            Loading = false;
            return WizardLoad.Ready;
        }

        Loading = true;
        LoadError = null;
        Raise();
        try
        {
            return await RefreshStateAsync(cancellationToken);
        }
        finally
        {
            Loading = false;
            Raise();
        }
    }

    private async Task<WizardLoad> RefreshStateAsync(CancellationToken cancellationToken)
    {
        var state = await client.GetStateAsync(cancellationToken);
        if (state.IsConflict)
        {
            return WizardLoad.AlreadyDone;
        }

        if (!state.Ok || state.Value is null)
        {
            LoadError = state.Message ?? "The server did not answer as expected.";
            return WizardLoad.Failed;
        }

        var value = state.Value;
        MinPasswordLength = value.MinPasswordLength;
        FixedMaxStorageGb = value.FixedMaxStorageGb;
        if (ServerName.Length == 0)
        {
            ServerName = value.SuggestedServerName;
        }

        if (value.StorageRoot is not null)
        {
            // The folder is decided already: show it, with its free space.
            StorageFixed = true;
            Drives = [];
            _folderPath = value.StorageRoot;
            Report = value.Storage;
            return WizardLoad.Ready;
        }

        StorageFixed = false;
        var drives = await client.GetDrivesAsync(cancellationToken);
        if (!drives.Ok || drives.Value is null)
        {
            LoadError = drives.Message ?? "The server could not list its drives.";
            return WizardLoad.Failed;
        }

        Drives = drives.Value.Drives;
        if (_folderPath.Length == 0)
        {
            // Start with the folder suggested on the best drive, already checked, so its free space shows at once.
            var best = Drives.FirstOrDefault(d => d.IsRecommended) ?? Drives.FirstOrDefault();
            if (best is not null)
            {
                _folderPath = best.SuggestedFolder;
                await CheckFolderCoreAsync(cancellationToken);
            }
        }

        return WizardLoad.Ready;
    }

    // ----- Step 1 actions -----

    /// <summary>Picks a drive: its suggested folder goes in the text box and is checked.</summary>
    public async Task SelectDriveAsync(DriveResponse drive, CancellationToken cancellationToken)
    {
        FolderPath = drive.SuggestedFolder;
        await CheckFolderAsync(cancellationToken);
    }

    /// <summary>Asks the server to check the folder in the text box. The server writes nothing.</summary>
    public async Task CheckFolderAsync(CancellationToken cancellationToken)
    {
        _errors.Remove(SetupFields.Path);
        if (string.IsNullOrWhiteSpace(FolderPath))
        {
            Report = null;
            _errors[SetupFields.Path] = "Type the folder where the photos should be kept, or pick a drive.";
            Raise();
            return;
        }

        await WorkAsync("Checking the folder...", () => CheckFolderCoreAsync(cancellationToken));
    }

    private async Task CheckFolderCoreAsync(CancellationToken cancellationToken)
    {
        var outcome = await client.CheckFolderAsync(FolderPath.Trim(), cancellationToken);
        if (!outcome.Ok || outcome.Value is null)
        {
            Report = null;
            _errors[SetupFields.Path] = outcome.ErrorFor("path") ?? outcome.Message ?? "The folder could not be checked.";
            return;
        }

        Report = outcome.Value;
        ConfirmWarnings = false;
    }

    // ----- Moving between steps -----

    /// <summary>The "Next" button of the current step ("Use this folder" on step 1, "Finish" on step 4).</summary>
    public async Task<WizardMove> NextAsync(CancellationToken cancellationToken)
    {
        if (Busy)
        {
            return WizardMove.Stay;
        }

        switch (Step)
        {
            case StorageStep:
                return await UseFolderAsync(cancellationToken);
            case AdminStep:
                return MoveTo(CheckAdmin(), LimitStep);
            case LimitStep:
                return MoveTo(CheckLimit(), NameStep);
            case NameStep:
                return await FinishAsync(cancellationToken);
            default:
                return WizardMove.Stay;
        }
    }

    /// <summary>The "Back" button. Not possible after the account was made (step 5).</summary>
    public void Back()
    {
        if (Busy || Step is StorageStep or DoneStep)
        {
            return;
        }

        _errors.Clear();
        Step--;
        Raise();
    }

    private WizardMove MoveTo(bool valid, int toStep)
    {
        if (valid)
        {
            Step = toStep;
        }

        Raise();
        return valid ? WizardMove.Moved : WizardMove.Stay;
    }

    // ----- Step 1: use the folder -----

    private async Task<WizardMove> UseFolderAsync(CancellationToken cancellationToken)
    {
        _errors.Clear();
        if (StorageFixed)
        {
            return MoveTo(true, AdminStep);
        }

        if (Report is null)
        {
            await CheckFolderAsync(cancellationToken); // "Use this folder" before "Check": check it now, and show the result
            if (Report is null || !CanUseFolder)
            {
                return WizardMove.Stay;
            }
        }

        if (!Report.CanUse)
        {
            _errors[SetupFields.Path] = "This folder cannot be used. Read the message above, or choose another folder.";
            Raise();
            return WizardMove.Stay;
        }

        if (Report.NeedsConfirmation && !ConfirmWarnings)
        {
            _errors[SetupFields.Path] = "Read the warnings above and tick \"Use this folder anyway\", or choose another folder.";
            Raise();
            return WizardMove.Stay;
        }

        var chosen = await WorkAsync("Preparing the storage folder... This takes a few seconds.", async () =>
        {
            var answer = await client.ChooseStorageAsync(FolderPath.Trim(), ConfirmWarnings, cancellationToken);
            if (!answer.Ok)
            {
                _errors[SetupFields.Path] = answer.ErrorFor("path") ?? answer.Message ?? "The folder could not be used.";
                return false;
            }

            // The server restarts now. Wait until it answers again, in normal mode.
            if (!await WaitForServerAsync(cancellationToken))
            {
                _errors[SetupFields.General] =
                    "The server did not come back within a minute. Look at the server's window or log file, " +
                    "then reload this page.";
                return false;
            }

            return true;
        });
        if (!chosen)
        {
            return WizardMove.Stay;
        }

        // The folder is chosen. If it already held a library (with accounts), there is nothing left to set up.
        var load = await WorkAsync("Reading the new storage folder...", () => RefreshStateAsync(cancellationToken));
        Raise();
        return load switch
        {
            WizardLoad.AlreadyDone => WizardMove.GoToLogin,
            WizardLoad.Ready => MoveTo(true, AdminStep),
            _ => WizardMove.Stay,
        };
    }

    /// <summary>
    /// After the storage folder was chosen the server restarts. Asks it every second whether it is back in
    /// normal mode (<c>StorageReady</c>). False if it did not come back within <see cref="WaitLimit"/>.
    /// </summary>
    public async Task<bool> WaitForServerAsync(CancellationToken cancellationToken)
    {
        var giveUpAt = time.GetUtcNow() + WaitLimit;
        while (true)
        {
            try
            {
                await serverInfo.RefreshAsync(cancellationToken);
                if (serverInfo.Info?.StorageReady == true)
                {
                    return true;
                }
            }
            catch (HttpRequestException)
            {
                // The server is down for a moment: that is the restart. Keep asking.
            }

            if (time.GetUtcNow() >= giveUpAt)
            {
                return false;
            }

            await Task.Delay(PollEvery, time, cancellationToken);
        }
    }

    // ----- Step 2: admin -----

    private bool CheckAdmin()
    {
        _errors.Clear();
        var name = UserName.Trim();
        if (name.Length is 0 or > SetupRequest.MaxUserNameLength)
        {
            _errors[SetupFields.UserName] = $"Choose a user name of 1 to {SetupRequest.MaxUserNameLength} characters.";
        }

        if (Password.Length < MinPasswordLength)
        {
            _errors[SetupFields.Password] = $"The password needs at least {MinPasswordLength} characters.";
        }
        else if (Password.Length > SetupRequest.MaxPasswordLength)
        {
            _errors[SetupFields.Password] = $"The password can have at most {SetupRequest.MaxPasswordLength} characters.";
        }

        if (PasswordAgain != Password)
        {
            _errors[SetupFields.PasswordAgain] = "The two passwords are not the same.";
        }

        return _errors.Count == 0;
    }

    // ----- Step 3: limit -----

    /// <summary>The limit to send: null for no limit (or when the config file decides).</summary>
    private int? RequestedLimitGb =>
        FixedMaxStorageGb is null && LimitEnabled && int.TryParse(LimitGbText.Trim(), out var gb) ? gb : null;

    private bool CheckLimit()
    {
        _errors.Clear();
        if (FixedMaxStorageGb is not null || !LimitEnabled)
        {
            return true;
        }

        if (!int.TryParse(LimitGbText.Trim(), out var gb) || gb < 1)
        {
            _errors[SetupFields.MaxStorageGb] = "Type a whole number of GB (1 or more), or choose \"No limit\".";
        }
        else if (StorageTotalBytes is { } total && gb > ByteFormat.WholeGigabytes(total))
        {
            _errors[SetupFields.MaxStorageGb] =
                $"The disk is only {ByteFormat.Gigabytes(total)} big. Choose a smaller limit, or \"No limit\".";
        }

        return _errors.Count == 0;
    }

    // ----- Step 4: name, then everything is sent -----

    private bool CheckName()
    {
        _errors.Clear();
        var name = ServerName.Trim();
        if (name.Length is 0 || name.Length > SetupRequest.MaxServerNameLength || name.Any(char.IsControl))
        {
            _errors[SetupFields.ServerName] = $"Give the server a name of 1 to {SetupRequest.MaxServerNameLength} characters.";
        }

        return _errors.Count == 0;
    }

    private async Task<WizardMove> FinishAsync(CancellationToken cancellationToken)
    {
        if (!CheckName())
        {
            Raise();
            return WizardMove.Stay;
        }

        var request = new SetupRequest
        {
            UserName = UserName.Trim(),
            Password = Password,
            ServerName = ServerName.Trim(),
            MaxStorageGb = RequestedLimitGb,
        };

        var outcome = await WorkAsync("Setting up the server...", () => client.CreateAdminAsync(request, cancellationToken));
        if (outcome.IsConflict)
        {
            return WizardMove.GoToLogin; // someone else finished the setup first
        }

        if (!outcome.Ok)
        {
            ShowServerErrors(outcome);
            return WizardMove.Stay;
        }

        _accountCreated = true; // before the login: see LoadAsync
        RecoveryCode = outcome.Value?.RecoveryCode; // shown once on the last page (task 4.10)
        RecoveryCodeWrittenDown = false;
        AdminName = request.UserName;
        FinalServerName = request.ServerName!;
        await WorkAsync("Logging in...", () => LogInAndLoadAddressesAsync(request, cancellationToken));
        Password = "";
        PasswordAgain = ""; // do not keep the password in memory longer than needed
        Step = DoneStep;
        Raise();
        return WizardMove.Moved;
    }

    private async Task LogInAndLoadAddressesAsync(SetupRequest request, CancellationToken cancellationToken)
    {
        try
        {
            await serverInfo.RefreshAsync(cancellationToken); // the start gate now sees "setup done"
        }
        catch (HttpRequestException)
        {
            // Not important now: the next page asks again.
        }

        var login = await session.LoginAsync(request.UserName, request.Password, DeviceName, cancellationToken);
        if (!login.Succeeded)
        {
            LoginProblem = login.ErrorMessage;
            return;
        }

        var addresses = await client.GetPhoneAddressesAsync(cancellationToken);
        PhoneAddresses = addresses.Ok ? addresses.Value : null;
    }

    /// <summary>Puts each error of the server under its field, and goes to the first step that has one.</summary>
    private void ShowServerErrors(ApiOutcome outcome)
    {
        _errors.Clear();
        int? firstStep = null;
        foreach (var (field, step) in FieldSteps)
        {
            if (outcome.ErrorFor(field) is { } message)
            {
                _errors[field] = message;
                firstStep = Math.Min(firstStep ?? step, step);
            }
        }

        if (firstStep is null)
        {
            _errors[SetupFields.General] = outcome.Message ?? "Setup did not work.";
        }
        else
        {
            Step = firstStep.Value;
        }

        Raise();
    }

    /// <summary>The step that shows each field.</summary>
    private static readonly Dictionary<string, int> FieldSteps = new()
    {
        [SetupFields.Path] = StorageStep,
        [SetupFields.UserName] = AdminStep,
        [SetupFields.Password] = AdminStep,
        [SetupFields.MaxStorageGb] = LimitStep,
        [SetupFields.ServerName] = NameStep,
    };

    // ----- Busy -----

    private async Task WorkAsync(string message, Func<Task> work) =>
        await WorkAsync<bool>(message, async () =>
        {
            await work();
            return true;
        });

    private async Task<T> WorkAsync<T>(string message, Func<Task<T>> work)
    {
        Busy = true;
        BusyMessage = message;
        Raise();
        try
        {
            return await work();
        }
        finally
        {
            Busy = false;
            BusyMessage = null;
            Raise();
        }
    }

    private void Raise() => Changed?.Invoke();
}
