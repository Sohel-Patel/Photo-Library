using System.Globalization;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// Closes ANOTHER app's "isn't responding" box by pressing "Wait" (see <see cref="SystemDialogs"/>). Every phone check needs it: after a cold
/// start of the emulator the home screen hangs for a while, and Back does not close its box (3.R, 2026-12-31).
/// </summary>
public static class NotRespondingBox
{
    /// <summary>The package whose box was closed, or null when there was no such box (our own app's box is never touched).</summary>
    public static async Task<string?> PressWaitAsync(
        Func<IEnumerable<string>, CancellationToken, Task<string>> adb, CancellationToken cancellationToken, TimeSpan? pause = null)
    {
        string? closed = null;
        for (var i = 0; i < 3; i++)
        {
            var package = SystemDialogs.NotRespondingPackage(await adb(["shell", "dumpsys", "window"], cancellationToken));
            if (package is null || package == PhoneApp.PackageId)
            {
                return closed;
            }

            if (SystemDialogs.WaitButton(await adb(["exec-out", "uiautomator", "dump", "/dev/tty"], cancellationToken)) is not { } point)
            {
                return closed;
            }

            await adb(["shell", "input", "tap", point.X.ToString(CultureInfo.InvariantCulture), point.Y.ToString(CultureInfo.InvariantCulture)], cancellationToken);
            await Task.Delay(pause ?? TimeSpan.FromSeconds(2), cancellationToken);
            closed = package;
        }

        return closed;
    }
}
