using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The "isn't responding" box of another app, with a pretend adb.</summary>
public sealed class NotRespondingBoxTests
{
    private const string Box = "mCurrentFocus=Window{1a u0 Application Not Responding: com.google.android.apps.nexuslauncher}";
    private const string Dump = "<node resource-id=\"android:id/aerr_wait\" bounds=\"[100,200][300,400]\" />";

    private readonly List<string> _taps = [];

    private Func<IEnumerable<string>, CancellationToken, Task<string>> Phone(Func<string> focus) => (arguments, _) =>
    {
        var line = string.Join(' ', arguments);
        if (line.Contains("input tap", StringComparison.Ordinal))
        {
            _taps.Add(line);
        }

        return Task.FromResult(line.Contains("dumpsys", StringComparison.Ordinal) ? focus() : Dump);
    };

    [Fact]
    public async Task AnotherAppsBox_IsClosedWithWait()
    {
        var closed = await NotRespondingBox.PressWaitAsync(Phone(() => _taps.Count == 0 ? Box : ""), default, TimeSpan.Zero);

        Assert.Equal("com.google.android.apps.nexuslauncher", closed);
        Assert.Equal("shell input tap 200 300", Assert.Single(_taps));
    }

    [Fact]
    public async Task OurOwnAppsBox_IsNeverTouched()
    {
        var own = $"mCurrentFocus=Window{{1a u0 Application Not Responding: {PhoneApp.PackageId}}}";

        Assert.Null(await NotRespondingBox.PressWaitAsync(Phone(() => own), default, TimeSpan.Zero));
        Assert.Empty(_taps);
    }
}
