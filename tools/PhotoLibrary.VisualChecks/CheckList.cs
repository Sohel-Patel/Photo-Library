using PhotoLibrary.VisualChecks.Checks;

namespace PhotoLibrary.VisualChecks;

/// <summary>Every check that exists. Add the check of a new task here.</summary>
public static class CheckList
{
    public static IReadOnlyList<IVisualCheck> All { get; } =
    [
        new SignedLinksCheck(),
        new WebAppLoadsCheck(),
        new WebShellCheck(),
        new SetupWizardCheck(),
        new TimelineCheck(),
        new ViewerCheck(),
        new TrashCheck(),
        new VideoPosterCheck(),
        new NetworkAccessCheck(),
        new PhoneAppCheck(),
        new PhoneConnectCheck(),
        new PhonePhotosCheck(),
        new PhoneOnlineStatusCheck(),
        new EmulatorStartCheck(),
        new EmulatorStopCheck(),
        new ScreenFitCheck(),
        new ScreenFitRestoreCheck(),
        new ScreenFitWebCheck(),
        new PairingCheck(),
        new PhoneBackupEngineCheck(),
        new PhoneBackupAccessCheck(),
        new GateSeedCheck(),
        new GateUnseedCheck(),
        new GateProofCheck(),
        new WindowsServiceCheck(),
        new InstalledServiceCheck(),
        new RestoreInstalledServerCheck(),
        new LibraryNotFoundCheck(),
        new AdminResetCheck(),
        new FindServerCheck(),
        new FamilyAccountsCheck(),
        new SelectPhotosCheck(),
        new EncryptionCheck(),
        new AutomaticBackupCheck(),
    ];
}
