using PhotoLibrary.VisualChecks.Windows;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 5.4h, <c>--check 4.1-restore</c>: puts the installed server back when check 4.1 Part B (with its one-run switch) was cut off in the middle, for
/// example because the PC was switched off. It does nothing when nothing waits. Needs Administrator (one prompt).
/// </summary>
public sealed class RestoreInstalledServerCheck : IVisualCheck
{
    public string Name => "4.1-restore";

    public string Description => "Puts the installed PhotoLibrary server back after a check 4.1 Part B that was cut off (one UAC prompt; does nothing when nothing waits)";

    public bool NeedsLogin => false;

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            run.Skip("This is about the Windows service and runs only on Windows");
            return;
        }

        if (!InstalledServerKeeper.IsAside)
        {
            run.Check(true, "No installed server waits to be put back: nothing to do");
            return;
        }

        if (WindowsMachine.IsAdministrator())
        {
            await InstalledServerKeeper.PutBackAsync(run);
            return;
        }

        await WindowsServiceCheck.RunElevatedAsync(run, TempServer.FindRepoRoot(AppContext.BaseDirectory),
            new Dictionary<string, string> { [InstalledServerKeeper.RestoreOnlyVariable] = "1" }, cancellationToken);
    }
}
