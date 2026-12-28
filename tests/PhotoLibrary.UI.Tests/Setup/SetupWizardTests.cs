using System.Net.Http.Json;
using PhotoLibrary.Contracts.Setup;
using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Setup;

namespace PhotoLibrary.UI.Tests.Setup;

/// <summary>The rules of the setup wizard, step by step, against the pretend server (see FakeServer).</summary>
public sealed class SetupWizardTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly SetupWizard _wizard;

    public SetupWizardTests()
    {
        _wizard = new SetupWizard(
            new SetupClient(_app.Api),
            new ServerInfoState(new ApiClient(_app.Api)),
            _app.Session,
            _app.Clock);
    }

    public void Dispose() => _app.Dispose();

    // ----- Loading -----

    [Fact]
    public async Task InSetupMode_TheWizardShowsDrivesAndChecksTheSuggestedFolder()
    {
        _app.Server.StartInSetupMode();

        var load = await _wizard.LoadAsync(CancellationToken.None);

        Assert.Equal(WizardLoad.Ready, load);
        Assert.False(_wizard.StorageFixed);
        Assert.Equal(2, _wizard.Drives.Count);
        Assert.Equal(@"D:\PhotoLibrary", _wizard.FolderPath); // the recommended drive
        Assert.NotNull(_wizard.Report); // already checked: the free space shows at once
        Assert.Equal("MY-PC", _wizard.ServerName); // the computer's name is the first idea for the server name
    }

    [Fact]
    public async Task WhenTheFolderIsFixed_TheWizardShowsItAndOffersNoChoice()
    {
        _app.Server.StartBeforeSetup(); // the storage folder comes from the config file

        var load = await _wizard.LoadAsync(CancellationToken.None);

        Assert.Equal(WizardLoad.Ready, load);
        Assert.True(_wizard.StorageFixed);
        Assert.Equal(@"D:\PhotoLibrary", _wizard.FolderPath);
        Assert.Empty(_wizard.Drives);
        Assert.Equal(1000L * 1024 * 1024 * 1024, _wizard.StorageTotalBytes);
    }

    [Fact]
    public async Task Wizard_SkipsFolderChoice_WhenFolderIsFixed()
    {
        _app.Server.StartBeforeSetup();
        await _wizard.LoadAsync(CancellationToken.None);

        var move = await _wizard.NextAsync(CancellationToken.None);

        Assert.Equal(WizardMove.Moved, move);
        Assert.Equal(SetupWizard.AdminStep, _wizard.Step);
        Assert.Empty(_app.Server.ChosenFolders); // nothing was chosen: there is nothing to choose
    }

    [Fact]
    public async Task WhenSetupIsAlreadyDone_TheWizardSaysSo()
    {
        var load = await _wizard.LoadAsync(CancellationToken.None); // the fake server starts with setup done

        Assert.Equal(WizardLoad.AlreadyDone, load);
    }

    [Fact]
    public async Task WhenTheServerIsDown_TheWizardGivesAMessage()
    {
        _app.Server.IsDown = true;

        var load = await _wizard.LoadAsync(CancellationToken.None);

        Assert.Equal(WizardLoad.Failed, load);
        Assert.Equal(AuthSession.CannotReachServer, _wizard.LoadError);
    }

    // ----- Step 1: the storage folder -----

    [Fact]
    public async Task TypingANewFolder_RemovesTheOldCheckAndTheTick()
    {
        await StartInSetupModeAsync();
        _wizard.ConfirmWarnings = true;

        _wizard.FolderPath = @"E:\Photos";

        Assert.Null(_wizard.Report); // the old check was about another folder
        Assert.False(_wizard.ConfirmWarnings);
    }

    [Fact]
    public async Task PickingADrive_PutsItsFolderInTheBoxAndChecksIt()
    {
        await StartInSetupModeAsync();
        var systemDrive = _wizard.Drives.Single(d => d.IsSystemDrive);

        await _wizard.SelectDriveAsync(systemDrive, CancellationToken.None);

        Assert.Equal(@"C:\PhotoLibrary", _wizard.FolderPath);
        Assert.Equal(@"C:\PhotoLibrary", _wizard.Report!.Path);
    }

    [Fact]
    public async Task EmptyFolderBox_GivesAMessageUnderTheBox()
    {
        await StartInSetupModeAsync();
        _wizard.FolderPath = "  ";

        await _wizard.CheckFolderAsync(CancellationToken.None);

        Assert.NotNull(_wizard.ErrorFor(SetupFields.Path));
        Assert.Null(_wizard.Report);
    }

    [Fact]
    public async Task FolderWithWarnings_NeedsTheTick()
    {
        _app.Server.CheckFolderAnswer = path => FakeServer.WithIssue(
            FakeServer.GoodFolder(path), "SystemDrive", "Warning", "This is the system drive.");
        await StartInSetupModeAsync();

        var withoutTick = await _wizard.NextAsync(CancellationToken.None);
        _wizard.ConfirmWarnings = true;
        var withTick = await RunWithClockAsync(_wizard.NextAsync(CancellationToken.None));

        Assert.Equal(WizardMove.Stay, withoutTick);

        Assert.Equal(WizardMove.Moved, withTick);
        var chosen = Assert.Single(_app.Server.ChosenFolders);
        Assert.True(chosen.ConfirmWarnings);
    }

    [Fact]
    public async Task FolderWithWarnings_WithoutTheTick_SaysWhatToDo()
    {
        _app.Server.CheckFolderAnswer = path => FakeServer.WithIssue(
            FakeServer.GoodFolder(path), "NetworkDrive", "Warning", "This is a network drive.");
        await StartInSetupModeAsync();

        var move = await _wizard.NextAsync(CancellationToken.None);

        Assert.Equal(WizardMove.Stay, move);
        Assert.Contains("Use this folder anyway", _wizard.ErrorFor(SetupFields.Path));
        Assert.Empty(_app.Server.ChosenFolders); // nothing was sent to the server
    }

    [Fact]
    public async Task FolderThatCannotBeUsed_DoesNotMove()
    {
        _app.Server.CheckFolderAnswer = path => FakeServer.WithIssue(
            FakeServer.GoodFolder(path), "NotEnoughSpace", "Error", "Only 1.0 GB free.");
        await StartInSetupModeAsync();

        var move = await _wizard.NextAsync(CancellationToken.None);

        Assert.Equal(WizardMove.Stay, move);
        Assert.Equal(SetupWizard.StorageStep, _wizard.Step);
        Assert.NotNull(_wizard.ErrorFor(SetupFields.Path));
        Assert.Empty(_app.Server.ChosenFolders);
    }

    [Fact]
    public async Task UsingAGoodFolder_WaitsForTheRestart_ThenShowsTheAdminStep()
    {
        await StartInSetupModeAsync();

        var move = await RunWithClockAsync(_wizard.NextAsync(CancellationToken.None));

        Assert.Equal(WizardMove.Moved, move);
        Assert.Equal(SetupWizard.AdminStep, _wizard.Step);
        Assert.True(_wizard.StorageFixed); // the folder is chosen now: step 1 shows it as fixed
        Assert.Equal(@"D:\PhotoLibrary", Assert.Single(_app.Server.ChosenFolders).Path);
        Assert.False(_wizard.Busy);
    }

    [Fact]
    public async Task FolderTheServerRefuses_StaysOnStepOneWithTheMessage()
    {
        _app.Server.RefuseStorageWith = "The server cannot use this folder.";
        await StartInSetupModeAsync();

        var move = await _wizard.NextAsync(CancellationToken.None);

        Assert.Equal(WizardMove.Stay, move);
        Assert.Equal("The server cannot use this folder.", _wizard.ErrorFor(SetupFields.Path));
        Assert.Equal(SetupWizard.StorageStep, _wizard.Step);
    }

    [Fact]
    public async Task ServerThatDoesNotComeBack_StaysOnStepOneAndSaysSo()
    {
        _app.Server.NeverComesBack = true;
        await StartInSetupModeAsync();

        var move = await RunWithClockAsync(_wizard.NextAsync(CancellationToken.None));

        Assert.Equal(WizardMove.Stay, move);
        Assert.Contains("did not come back", _wizard.ErrorFor(SetupFields.General));
        Assert.False(_wizard.Busy);
    }

    [Fact]
    public async Task FolderThatAlreadyHoldsALibrary_EndsTheWizard()
    {
        _app.Server.ChosenFolderHasLibrary = true; // its accounts are used: nothing is left to set up
        await StartInSetupModeAsync();

        var move = await RunWithClockAsync(_wizard.NextAsync(CancellationToken.None));

        Assert.Equal(WizardMove.GoToLogin, move);
    }

    [Fact]
    public async Task WaitForServer_ReturnsWhenStorageIsReady()
    {
        _app.Server.StartInSetupMode();
        await _wizard.LoadAsync(CancellationToken.None);
        await _app.Api.PostAsync("api/v1/setup/storage", JsonContent.Create(new ChooseStorageRequest { Path = @"D:\PhotoLibrary" }));

        var ready = await RunWithClockAsync(_wizard.WaitForServerAsync(CancellationToken.None));

        Assert.True(ready);
    }

    [Fact]
    public async Task WaitForServer_GivesUpAfter60Seconds()
    {
        _app.Server.NeverComesBack = true;
        _app.Server.StartInSetupMode();
        await _wizard.LoadAsync(CancellationToken.None);
        await _app.Api.PostAsync("api/v1/setup/storage", JsonContent.Create(new ChooseStorageRequest { Path = @"D:\PhotoLibrary" }));
        var before = _app.Clock.GetUtcNow();

        var ready = await RunWithClockAsync(_wizard.WaitForServerAsync(CancellationToken.None));

        Assert.False(ready);
        Assert.True(_app.Clock.GetUtcNow() - before >= SetupWizard.WaitLimit, "It must wait the full minute before giving up.");
    }

    // ----- Step 2: the admin account -----

    [Fact]
    public async Task Wizard_PasswordsMustMatch()
    {
        await StartAtStepAsync(SetupWizard.AdminStep);
        _wizard.UserName = "admin";
        _wizard.Password = "a long password";
        _wizard.PasswordAgain = "another long password";

        var move = await _wizard.NextAsync(CancellationToken.None);

        Assert.Equal(WizardMove.Stay, move);
        Assert.Equal(SetupWizard.AdminStep, _wizard.Step);
        Assert.NotNull(_wizard.ErrorFor(SetupFields.PasswordAgain)); // under the second box
        Assert.Null(_wizard.ErrorFor(SetupFields.Password));
    }

    [Fact]
    public async Task PasswordShorterThanTheServerMinimum_IsRefused()
    {
        await StartAtStepAsync(SetupWizard.AdminStep);
        _wizard.UserName = "admin";
        _wizard.Password = _wizard.PasswordAgain = "short"; // the server wants 8

        await _wizard.NextAsync(CancellationToken.None);

        Assert.Contains("at least 8", _wizard.ErrorFor(SetupFields.Password));
        Assert.Equal(SetupWizard.AdminStep, _wizard.Step);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task EmptyUserName_IsRefused(string userName)
    {
        await StartAtStepAsync(SetupWizard.AdminStep);
        _wizard.UserName = userName;
        _wizard.Password = _wizard.PasswordAgain = "a long password";

        await _wizard.NextAsync(CancellationToken.None);

        Assert.NotNull(_wizard.ErrorFor(SetupFields.UserName));
        Assert.Equal(SetupWizard.AdminStep, _wizard.Step);
    }

    [Fact]
    public async Task GoodAdminDetails_MoveToTheLimitStep_AndClearOldMessages()
    {
        await StartAtStepAsync(SetupWizard.AdminStep);
        await _wizard.NextAsync(CancellationToken.None); // empty: gives messages
        Assert.NotNull(_wizard.ErrorFor(SetupFields.UserName));
        FillAdmin();

        var move = await _wizard.NextAsync(CancellationToken.None);

        Assert.Equal(WizardMove.Moved, move);
        Assert.Equal(SetupWizard.LimitStep, _wizard.Step);
        Assert.Null(_wizard.ErrorFor(SetupFields.UserName));
    }

    // ----- Step 3: the storage limit -----

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("abc")]
    [InlineData("")]
    public async Task Wizard_StorageLimit_MustBeAtLeastOneGb_OrNoLimit(string typed)
    {
        await StartAtStepAsync(SetupWizard.LimitStep);
        _wizard.LimitEnabled = true;
        _wizard.LimitGbText = typed;

        var move = await _wizard.NextAsync(CancellationToken.None);

        Assert.Equal(WizardMove.Stay, move);
        Assert.NotNull(_wizard.ErrorFor(SetupFields.MaxStorageGb));
    }

    [Fact]
    public async Task NoLimit_IsTheDefault_AndMovesOn()
    {
        await StartAtStepAsync(SetupWizard.LimitStep);

        var move = await _wizard.NextAsync(CancellationToken.None);

        Assert.Equal(WizardMove.Moved, move);
        Assert.Equal(SetupWizard.NameStep, _wizard.Step);
    }

    [Fact]
    public async Task StorageLimitBiggerThanTheDisk_IsRefused()
    {
        await StartAtStepAsync(SetupWizard.LimitStep); // the fake disk is 1000 GB
        _wizard.LimitEnabled = true;
        _wizard.LimitGbText = "1001";

        await _wizard.NextAsync(CancellationToken.None);

        Assert.Contains("1000.0 GB", _wizard.ErrorFor(SetupFields.MaxStorageGb));
    }

    [Fact]
    public async Task StorageLimitEqualToTheDisk_IsAccepted()
    {
        await StartAtStepAsync(SetupWizard.LimitStep);
        _wizard.LimitEnabled = true;
        _wizard.LimitGbText = " 1000 "; // spaces are ignored

        Assert.Equal(WizardMove.Moved, await _wizard.NextAsync(CancellationToken.None));
    }

    [Fact]
    public async Task StorageLimitFromTheConfigFile_IsNotAskedFor()
    {
        _app.Server.FixedMaxStorageGb = 300;
        await StartAtStepAsync(SetupWizard.LimitStep);
        _wizard.LimitEnabled = true; // even if the page left this on, the config file decides
        _wizard.LimitGbText = "5";

        Assert.Equal(300, _wizard.FixedMaxStorageGb);
        Assert.Equal(WizardMove.Moved, await _wizard.NextAsync(CancellationToken.None));
        _wizard.ServerName = "Home";
        await _wizard.NextAsync(CancellationToken.None);
        Assert.Null(Assert.Single(_app.Server.SetupRequests).MaxStorageGb);
    }

    // ----- Step 4: the server name -----

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Line one\nLine two")]
    public async Task Wizard_ServerName_MustNotBeEmpty(string name)
    {
        await StartAtStepAsync(SetupWizard.NameStep);
        _wizard.ServerName = name;

        var move = await _wizard.NextAsync(CancellationToken.None);

        Assert.Equal(WizardMove.Stay, move);
        Assert.NotNull(_wizard.ErrorFor(SetupFields.ServerName));
        Assert.Empty(_app.Server.SetupRequests); // nothing was sent
    }

    [Fact]
    public async Task ServerNameLongerThan50_IsRefused()
    {
        await StartAtStepAsync(SetupWizard.NameStep);
        _wizard.ServerName = new string('x', 51);

        await _wizard.NextAsync(CancellationToken.None);

        Assert.NotNull(_wizard.ErrorFor(SetupFields.ServerName));
    }

    // ----- Finishing -----

    [Fact]
    public async Task Finish_SendsEverythingTogether_LogsIn_AndShowsThePhoneAddress()
    {
        await StartAtStepAsync(SetupWizard.NameStep);
        _wizard.LimitEnabled = true;
        _wizard.LimitGbText = "250";
        _wizard.ServerName = "  Family photos ";
        _wizard.DeviceName = "Web: test";

        var move = await _wizard.NextAsync(CancellationToken.None);

        Assert.Equal(WizardMove.Moved, move);
        Assert.Equal(SetupWizard.DoneStep, _wizard.Step);
        var sent = Assert.Single(_app.Server.SetupRequests);
        Assert.Equal("admin", sent.UserName);
        Assert.Equal("Family photos", sent.ServerName); // spaces removed
        Assert.Equal(250, sent.MaxStorageGb);
        Assert.True(await _app.Session.IsLoggedInAsync(CancellationToken.None)); // logged in at once
        Assert.Null(_wizard.LoginProblem);
        Assert.Equal(["http://192.168.1.20:5080"], _wizard.PhoneAddresses!.Addresses);
        Assert.Equal("Family photos", _wizard.FinalServerName);
    }

    [Fact]
    public async Task SetupWizard_OpenAdminPagesIsOffUntilTheCodeIsWrittenDown()
    {
        // Task 4.10: the first recovery code is shown once on the last page, and the buttons wait for "I have written the code down".
        await StartAtStepAsync(SetupWizard.NameStep);
        await _wizard.NextAsync(CancellationToken.None);

        Assert.Equal(FakeServer.FirstRecoveryCode, _wizard.RecoveryCode);
        Assert.False(_wizard.CanLeaveDoneStep);
        _wizard.RecoveryCodeWrittenDown = true;
        Assert.True(_wizard.CanLeaveDoneStep);

        await _wizard.LoadAsync(CancellationToken.None); // the page is built again after the login: the code stays
        Assert.Equal(FakeServer.FirstRecoveryCode, _wizard.RecoveryCode);

        _wizard.ForgetRecoveryCode();
        Assert.Null(_wizard.RecoveryCode);
    }

    [Fact]
    public async Task AfterFinishing_LoadingAgain_KeepsTheLastStep()
    {
        // Logging in at the end makes Blazor build the page again, and the new page loads the wizard again.
        // The server says "setup is done" by then: the wizard must stay on its last step, not send the person home.
        await StartAtStepAsync(SetupWizard.NameStep);
        await _wizard.NextAsync(CancellationToken.None);
        Assert.Equal(SetupWizard.DoneStep, _wizard.Step);

        var load = await _wizard.LoadAsync(CancellationToken.None);

        Assert.Equal(WizardLoad.Ready, load);
        Assert.Equal(SetupWizard.DoneStep, _wizard.Step);
        Assert.False(_wizard.Loading);
        Assert.Equal("Home", _wizard.FinalServerName);
    }

    [Fact]
    public async Task LoadingWhileTheLoginHappens_DoesNotEndTheWizard()
    {
        // The real timing: Blazor builds the page again in the middle of the login, and the new page loads the wizard
        // then, before the wizard has reached its last step. The server already says "setup is done" at that moment.
        await StartAtStepAsync(SetupWizard.NameStep);
        Task<WizardLoad>? loadDuringLogin = null;
        _app.Session.LoginStateChanged += () => loadDuringLogin = _wizard.LoadAsync(CancellationToken.None);

        await _wizard.NextAsync(CancellationToken.None);

        Assert.NotNull(loadDuringLogin);
        Assert.Equal(WizardLoad.Ready, await loadDuringLogin); // not AlreadyDone: that would send the person home
        Assert.Equal(SetupWizard.DoneStep, _wizard.Step);
    }

    [Fact]
    public async Task Finish_WithoutALimit_SendsNoLimit()
    {
        await StartAtStepAsync(SetupWizard.NameStep);

        await _wizard.NextAsync(CancellationToken.None);

        Assert.Null(Assert.Single(_app.Server.SetupRequests).MaxStorageGb);
    }

    [Fact]
    public async Task Finish_ForgetsThePasswords()
    {
        await StartAtStepAsync(SetupWizard.NameStep);

        await _wizard.NextAsync(CancellationToken.None);

        Assert.Equal("", _wizard.Password);
        Assert.Equal("", _wizard.PasswordAgain);
    }

    [Fact]
    public async Task Finish_TellsTheStartGateThatSetupIsDone()
    {
        var info = new ServerInfoState(new ApiClient(_app.Api));
        var wizard = new SetupWizard(new SetupClient(_app.Api), info, _app.Session, _app.Clock);
        _app.Server.StartBeforeSetup();
        await wizard.LoadAsync(CancellationToken.None);
        var tellings = 0;
        info.Changed += () => tellings++;
        await GoToNameStepAsync(wizard);

        await wizard.NextAsync(CancellationToken.None);

        Assert.True(info.Info!.SetupDone);
        Assert.Equal("Home", info.ServerName);
        Assert.True(tellings > 0);
    }

    [Fact]
    public async Task Finish_WhenLoginDoesNotWork_StillShowsDone_WithTheProblem()
    {
        await StartAtStepAsync(SetupWizard.NameStep);
        _wizard.Password = _wizard.PasswordAgain = "not the one the fake server accepts"; // the account is made, the login fails

        var move = await _wizard.NextAsync(CancellationToken.None);

        Assert.Equal(WizardMove.Moved, move);
        Assert.Equal(SetupWizard.DoneStep, _wizard.Step);
        Assert.Equal(FakeServer.WrongPasswordMessage, _wizard.LoginProblem);
        Assert.Null(_wizard.PhoneAddresses);
    }

    [Fact]
    public async Task Finish_WhenSomeoneElseFinishedSetupFirst_GoesToLogin()
    {
        await StartAtStepAsync(SetupWizard.NameStep);
        _app.Server.SetupAlreadyDoneByOther = true;

        var move = await _wizard.NextAsync(CancellationToken.None);

        Assert.Equal(WizardMove.GoToLogin, move);
    }

    [Fact]
    public async Task Finish_WhenTheServerIsDown_StaysAndSaysSo()
    {
        await StartAtStepAsync(SetupWizard.NameStep);
        _app.Server.IsDown = true;

        var move = await _wizard.NextAsync(CancellationToken.None);

        Assert.Equal(WizardMove.Stay, move);
        Assert.Equal(AuthSession.CannotReachServer, _wizard.ErrorFor(SetupFields.General));
        Assert.Equal(SetupWizard.NameStep, _wizard.Step);
        Assert.Equal(FakeServer.Password, _wizard.Password); // kept: the person can try again
    }

    [Theory]
    [InlineData("userName", SetupWizard.AdminStep)]
    [InlineData("UserName", SetupWizard.AdminStep)] // the case of the field name does not matter
    [InlineData("password", SetupWizard.AdminStep)]
    [InlineData("maxStorageGb", SetupWizard.LimitStep)]
    [InlineData("serverName", SetupWizard.NameStep)]
    public async Task ServerFieldErrors_GoBackToTheRightStep(string field, int expectedStep)
    {
        await StartAtStepAsync(SetupWizard.NameStep);
        _app.Server.SetupErrors = new() { [field] = ["The server does not like this."] };

        var move = await _wizard.NextAsync(CancellationToken.None);

        Assert.Equal(WizardMove.Stay, move);
        Assert.Equal(expectedStep, _wizard.Step);
        Assert.Equal("The server does not like this.", _wizard.ErrorFor(char.ToLowerInvariant(field[0]) + field[1..]));
    }

    [Fact]
    public async Task SeveralServerErrors_GoToTheFirstStepWithAnError()
    {
        await StartAtStepAsync(SetupWizard.NameStep);
        _app.Server.SetupErrors = new()
        {
            ["serverName"] = ["Bad name."],
            ["maxStorageGb"] = ["Bad limit."],
        };

        await _wizard.NextAsync(CancellationToken.None);

        Assert.Equal(SetupWizard.LimitStep, _wizard.Step);
        Assert.Equal("Bad limit.", _wizard.ErrorFor(SetupFields.MaxStorageGb));
        Assert.Equal("Bad name.", _wizard.ErrorFor(SetupFields.ServerName)); // also kept, for when the person gets there
    }

    // ----- Back -----

    [Fact]
    public async Task Back_GoesToThePreviousStep_AndClearsMessages()
    {
        await StartAtStepAsync(SetupWizard.LimitStep);
        _wizard.LimitEnabled = true;
        _wizard.LimitGbText = "0";
        await _wizard.NextAsync(CancellationToken.None);
        Assert.NotNull(_wizard.ErrorFor(SetupFields.MaxStorageGb));

        _wizard.Back();

        Assert.Equal(SetupWizard.AdminStep, _wizard.Step);
        Assert.Null(_wizard.ErrorFor(SetupFields.MaxStorageGb));
    }

    [Fact]
    public async Task Back_KeepsWhatWasTyped()
    {
        await StartAtStepAsync(SetupWizard.LimitStep);

        _wizard.Back();

        Assert.Equal("admin", _wizard.UserName);
        Assert.Equal(FakeServer.Password, _wizard.Password);
    }

    [Fact]
    public async Task Back_DoesNothingOnTheFirstStep()
    {
        await StartInSetupModeAsync();

        _wizard.Back();

        Assert.Equal(SetupWizard.StorageStep, _wizard.Step);
    }

    [Fact]
    public async Task Back_IsNotPossibleAfterTheAccountWasMade()
    {
        await StartAtStepAsync(SetupWizard.NameStep);
        await _wizard.NextAsync(CancellationToken.None);

        _wizard.Back();

        Assert.Equal(SetupWizard.DoneStep, _wizard.Step);
    }

    [Fact]
    public async Task BackToStepOne_AfterTheFolderWasChosen_ShowsItAsFixed()
    {
        await StartInSetupModeAsync();
        await RunWithClockAsync(_wizard.NextAsync(CancellationToken.None));

        _wizard.Back();

        Assert.Equal(SetupWizard.StorageStep, _wizard.Step);
        Assert.True(_wizard.StorageFixed);
    }

    [Fact]
    public async Task ChangedEvent_IsRaisedWhileTheWizardWorks()
    {
        await StartAtStepAsync(SetupWizard.AdminStep);
        var raised = 0;
        _wizard.Changed += () => raised++;

        await _wizard.NextAsync(CancellationToken.None);

        Assert.True(raised > 0); // the page draws again
    }

    // ----- Helpers -----

    private async Task StartInSetupModeAsync()
    {
        _app.Server.StartInSetupMode();
        Assert.Equal(WizardLoad.Ready, await _wizard.LoadAsync(CancellationToken.None));
    }

    private void FillAdmin()
    {
        _wizard.UserName = "admin";
        _wizard.Password = _wizard.PasswordAgain = "a long password";
    }

    /// <summary>
    /// Starts the wizard (folder known from the config file) and answers every step before <paramref name="step"/> correctly.
    /// The admin password is the one the fake server accepts for login, so finishing also works.
    /// </summary>
    private async Task StartAtStepAsync(int step)
    {
        _app.Server.StartBeforeSetup();
        Assert.Equal(WizardLoad.Ready, await _wizard.LoadAsync(CancellationToken.None));
        await _wizard.NextAsync(CancellationToken.None); // step 1: the folder is fixed
        if (step > SetupWizard.AdminStep)
        {
            _wizard.UserName = "admin";
            _wizard.Password = _wizard.PasswordAgain = FakeServer.Password;
            await _wizard.NextAsync(CancellationToken.None);
        }

        if (step > SetupWizard.LimitStep)
        {
            await _wizard.NextAsync(CancellationToken.None); // no limit
        }

        if (step == SetupWizard.NameStep)
        {
            _wizard.ServerName = "Home";
        }

        Assert.Equal(step, _wizard.Step);
    }

    private static async Task GoToNameStepAsync(SetupWizard wizard)
    {
        await wizard.NextAsync(CancellationToken.None);
        wizard.UserName = "admin";
        wizard.Password = wizard.PasswordAgain = FakeServer.Password;
        await wizard.NextAsync(CancellationToken.None);
        await wizard.NextAsync(CancellationToken.None);
        wizard.ServerName = "Home";
    }

    /// <summary>
    /// Runs something that waits on the clock (the restart wait) and moves the fake clock on a second at a time,
    /// so the test needs no real waiting.
    /// </summary>
    private async Task<T> RunWithClockAsync<T>(Task<T> task)
    {
        for (var i = 0; i < 400 && !task.IsCompleted; i++)
        {
            _app.Clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(1);
        }

        return await task.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
