using System.Globalization;
using PhotoLibrary.Contracts.Admin.Users;
using PhotoLibrary.UI.Setup;

namespace PhotoLibrary.UI.Admin;

/// <summary>The things the admin can do to one account from the users page.</summary>
public enum UserAction
{
    None,
    TurnOff,
    TurnOn,
    Quota,
    Password,
    SignOut,
    Delete,
}

/// <summary>
/// The rules of the admin's users page (<c>/admin/users</c>, task 4.6e), in plain C# so they can be tested without a browser.
/// The page shows the list; a button asks a question first (<see cref="Ask"/>); only <see cref="ConfirmAsync"/> changes something,
/// and it calls the server. After every change the list is read again, so the page always shows what the server knows.
/// </summary>
public sealed class UsersPageState(AdminClient client, TimeProvider time)
{
    private const long BytesPerGb = 1024L * 1024 * 1024;
    private const double MaxQuotaGb = 1_000_000;

    /// <summary>Raised after every change of the state (the page draws itself again).</summary>
    public event Action? Changed;

    public IReadOnlyList<AdminUserItem> Users { get; private set; } = [];

    /// <summary>The line at the top: disk free, total used, server limit. Null until it is read (or when it cannot be read).</summary>
    public AdminOverviewResponse? Overview { get; private set; }

    public bool Loading { get; private set; } = true;

    /// <summary>Why the list could not be read, or null.</summary>
    public string? LoadError { get; private set; }

    /// <summary>The question that is open now, or <see cref="UserAction.None"/>.</summary>
    public UserAction Action { get; private set; }

    /// <summary>The account the open question is about.</summary>
    public AdminUserItem? Target { get; private set; }

    /// <summary>True while a change is on its way to the server (the buttons of the question are off).</summary>
    public bool Busy { get; private set; }

    /// <summary>What just happened, in a calm sentence ("Tell Anna the new password..."). Null when nothing.</summary>
    public string? Notice { get; private set; }

    /// <summary>A change that did not work, outside a form (for example "This account still has 3 photos..."). Null when nothing.</summary>
    public string? Error { get; private set; }

    // ---- the forms of the quota and the password questions ----

    /// <summary>The storage limit as typed, in GB ("10" or "2.5").</summary>
    public string QuotaGbText { get; set; } = "";

    /// <summary>The "No limit" switch.</summary>
    public bool NoLimit { get; set; }

    public string NewPassword { get; set; } = "";

    public string RepeatPassword { get; set; } = "";

    /// <summary>The problem with the form that is open (quota or password), shown inside it. Null when none.</summary>
    public string? FormError { get; private set; }

    /// <summary>The server's words about the new password (too short and so on), shown under its field.</summary>
    public string? PasswordFieldError { get; private set; }

    /// <summary>True when the admin has no recovery code yet (task 4.10, Q7): the page shows a calm box until one is made.</summary>
    public bool NoRecoveryCode { get; private set; }

    public const string NoRecoveryCodeText = "There is no recovery code for the admin account yet. Make one now on the Password page.";

    public DateTimeOffset Now => time.GetUtcNow();

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        Loading = true;
        Raise();
        var users = await client.GetUsersAsync(cancellationToken);
        if (users.Ok && users.Value is { } list)
        {
            Users = list;
            LoadError = null;
            Overview = (await client.GetOverviewAsync(cancellationToken)) is { Ok: true, Value: { } overview } ? overview : null;
            NoRecoveryCode = (await client.GetRecoveryCodeStatusAsync(cancellationToken)) is { Ok: true, Value.HasCode: false };
        }
        else
        {
            LoadError = users.CannotReach ? users.Message : "The list of accounts could not be read.";
        }

        Loading = false;
        Raise();
    }

    /// <summary>Opens the question for <paramref name="action"/> about <paramref name="user"/>. Nothing is sent yet.</summary>
    public void Ask(UserAction action, AdminUserItem user)
    {
        Action = action;
        Target = user;
        Notice = null;
        Error = null;
        FormError = null;
        PasswordFieldError = null;
        NewPassword = "";
        RepeatPassword = "";
        NoLimit = user.QuotaBytes is null;
        QuotaGbText = user.QuotaBytes is { } quota ? string.Create(CultureInfo.InvariantCulture, $"{quota / (double)BytesPerGb:0.##}") : "";
        Raise();
    }

    /// <summary>Closes the question. Nothing was changed.</summary>
    public void Cancel()
    {
        Close();
        Raise();
    }

    /// <summary>
    /// What the quota form says about the number typed now: "Anna already uses 12.0 GB, more than 10.0 GB. ..." or null.
    /// Lower than used is allowed (nothing is deleted); the admin is only told.
    /// </summary>
    public string? QuotaWarning =>
        Action == UserAction.Quota && Target is { } user && !NoLimit && TryReadQuota(out var bytes) && bytes < user.UsedBytes
            ? AdminTexts.QuotaBelowUsed(user.UserName, user.UsedBytes, bytes)
            : null;

    /// <summary>The "Save" / "Turn off" / ... button of the open question was pressed.</summary>
    public async Task ConfirmAsync(CancellationToken cancellationToken)
    {
        if (Action == UserAction.None || Target is not { } user || Busy)
        {
            return;
        }

        FormError = null;
        PasswordFieldError = null;

        long? quotaBytes = null;
        if (Action == UserAction.Quota && !NoLimit)
        {
            if (!TryReadQuota(out var typed))
            {
                FormError = "Type the limit as a number of GB, for example 10 or 2.5. Or choose \"No limit\".";
                Raise();
                return;
            }

            quotaBytes = typed;
        }

        if (Action == UserAction.Password)
        {
            if (NewPassword.Length == 0)
            {
                FormError = "Type the new password.";
                Raise();
                return;
            }

            if (!string.Equals(NewPassword, RepeatPassword, StringComparison.Ordinal))
            {
                FormError = "The two passwords are not the same.";
                Raise();
                return;
            }
        }

        Busy = true;
        Raise();
        try
        {
            switch (Action)
            {
                case UserAction.TurnOff:
                    await FinishAsync(await client.DisableAsync(user.Id, cancellationToken), $"{user.UserName} is turned off.", cancellationToken);
                    break;
                case UserAction.TurnOn:
                    await FinishAsync(await client.EnableAsync(user.Id, cancellationToken), $"{user.UserName} is turned on.", cancellationToken);
                    break;
                case UserAction.Quota:
                    var quotaText = quotaBytes is { } limit
                        ? $"The limit of {user.UserName} is now {AdminTexts.Size(limit)}."
                        : $"{user.UserName} has no storage limit now.";
                    if (quotaBytes is { } set && set < user.UsedBytes)
                    {
                        quotaText += " " + AdminTexts.QuotaBelowUsed(user.UserName, user.UsedBytes, set);
                    }

                    await FinishAsync(await client.SetQuotaAsync(user.Id, quotaBytes, cancellationToken), quotaText, cancellationToken);
                    break;
                case UserAction.Password:
                    var reset = await client.ResetPasswordAsync(user.Id, NewPassword, cancellationToken);
                    NewPassword = "";
                    RepeatPassword = "";
                    await FinishAsync(reset, AdminTexts.PasswordDone(user.UserName), cancellationToken);
                    break;
                case UserAction.SignOut:
                    var signedOut = await client.SignOutAsync(user.Id, cancellationToken);
                    await FinishAsync(signedOut, AdminTexts.SignedOut(user.UserName, signedOut.Value?.PhonesSignedOut ?? 0), cancellationToken);
                    break;
                case UserAction.Delete:
                    await FinishAsync(await client.DeleteAsync(user.Id, cancellationToken), $"The account {user.UserName} is deleted.", cancellationToken);
                    break;
            }
        }
        finally
        {
            Busy = false;
            Raise();
        }
    }

    /// <summary>On success: close the question, say what happened, read the list again. On failure: show the words where the person looks.</summary>
    private async Task FinishAsync(ApiOutcome outcome, string success, CancellationToken cancellationToken)
    {
        if (outcome.Ok)
        {
            Close();
            Notice = success;
            await LoadAsync(cancellationToken);
            return;
        }

        var message = outcome.ErrorFor("newPassword") ?? outcome.Message ?? "That did not work.";
        if (Action == UserAction.Password && outcome.ErrorFor("newPassword") is { } fieldError)
        {
            PasswordFieldError = fieldError;
        }
        else if (Action is UserAction.Quota or UserAction.Password)
        {
            FormError = message; // the form stays open, with the words inside it
        }
        else
        {
            Close();
            Error = message;
            await LoadAsync(cancellationToken); // the list may have changed since it was read (for example a photo was uploaded)
        }
    }

    private void Close()
    {
        Action = UserAction.None;
        Target = null;
        FormError = null;
        PasswordFieldError = null;
        NewPassword = "";
        RepeatPassword = "";
    }

    /// <summary>Reads the typed limit: a number above 0 and at most 1,000,000 GB, with a dot or a comma as the decimal sign.</summary>
    private bool TryReadQuota(out long bytes)
    {
        bytes = 0;
        var text = QuotaGbText.Trim().Replace(',', '.');
        if (!double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var gb) || gb <= 0 || gb > MaxQuotaGb)
        {
            return false;
        }

        bytes = Math.Max(1, (long)(gb * BytesPerGb));
        return true;
    }

    private void Raise() => Changed?.Invoke();
}
