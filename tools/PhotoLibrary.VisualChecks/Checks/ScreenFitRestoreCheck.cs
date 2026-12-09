using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// <c>--check 3.R-restore</c>: puts a phone or an emulator back as check 3.R found it, when that check was killed before it could (the cable
/// was pulled, the computer went off). It reads the small state file that check 3.R wrote before its first change, undoes only what differs,
/// reads the device again and says if anything is still different. The file is deleted only after a checked restore. Not a test of the app.
/// </summary>
public sealed class ScreenFitRestoreCheck : IVisualCheck
{
    public string Name => "3.R-restore";

    public string Description => "Puts a device back (size, density, text size, rotation, camera, navigation) after a check 3.R that was killed. A helper, not a test";

    public bool NeedsLogin => false;

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        var adb = await Adb.ConnectAsync(Environment.GetEnvironmentVariable("ANDROID_HOME"), run.Device, cancellationToken);
        var tool = new DeviceStateTool(adb, Path.Combine(StorageCopy.DefaultParent, "device-state"));
        var saved = tool.ReadLeftover();
        if (saved is null)
        {
            run.Note($"no state file for {adb.Serial} ({tool.StateFile}): the last check 3.R put the device back, or it never ran");
            run.Check(true, "There is nothing to put back");
            return;
        }

        run.Note($"state file found, saved {saved.SavedAtUtc:u}");
        var problems = new List<string>();
        var differences = await tool.RestoreAsync(saved, problems, cancellationToken);
        foreach (var problem in problems)
        {
            run.Note($"command said: {problem}");
        }

        run.Check(differences.Count == 0, "The device is back as it was" + (differences.Count == 0 ? "" : ": " + string.Join("; ", differences)));
        if (differences.Count == 0)
        {
            tool.DeleteStateFile();
        }
    }
}
