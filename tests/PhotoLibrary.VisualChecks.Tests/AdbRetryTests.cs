using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// Gate 3.9c (owner's decision): check 3.8 stopped because adb's client said "daemon not running; starting now at tcp:5037" for one command,
/// while the adb server was running all the time. Now such a command is run ONCE more; nothing else is retried, and no limit changes.
/// </summary>
public sealed class AdbRetryTests
{
    private const string DaemonMessage = "* daemon not running; starting now at tcp:5037\n";

    // A pretend adb: gives the answers in order and counts how often it was run.
    private sealed class PretendAdb(params (int ExitCode, string Text)[] answers)
    {
        public int Runs { get; private set; }

        public Task<(int ExitCode, string Text)> RunOnceAsync() => Task.FromResult(answers[Math.Min(Runs++, answers.Length - 1)]);
    }

    private static readonly string[] Status = ["shell", "am", "broadcast", "--es", "command", "status"];

    [Fact]
    public async Task DaemonNotRunning_IsTriedOnceMore_AndTheSecondAnswerCounts()
    {
        var adb = new PretendAdb((1, DaemonMessage), (0, "status: idle\n"));
        var notes = new List<string>();

        var (exitCode, text) = await Adb.RunWithOneRetryAsync(adb.RunOnceAsync, Status, notes.Add);

        Assert.Equal(0, exitCode);
        Assert.Equal("status: idle\n", text);
        Assert.Equal(2, adb.Runs);
        var note = Assert.Single(notes); // the retry is written down, never hidden
        Assert.Contains("daemon not running", note);
        Assert.Contains("adb shell am broadcast --es command status", note);
    }

    [Fact]
    public async Task DaemonNotRunningTwice_StaysAFailure_NoThirdTry()
    {
        var adb = new PretendAdb((1, DaemonMessage), (1, DaemonMessage), (0, "never reached"));

        var (exitCode, text) = await Adb.RunWithOneRetryAsync(adb.RunOnceAsync, Status, _ => { });

        Assert.Equal(1, exitCode);
        Assert.Contains("daemon not running", text);
        Assert.Equal(2, adb.Runs);
    }

    [Fact]
    public async Task OtherFailures_AreNotRetried()
    {
        var adb = new PretendAdb((1, "error: device 'DM9PU8JRDEEIBQOF' not found\n"), (0, "never reached"));

        var (exitCode, _) = await Adb.RunWithOneRetryAsync(adb.RunOnceAsync, Status, _ => { });

        Assert.Equal(1, exitCode);
        Assert.Equal(1, adb.Runs);
    }

    [Fact]
    public async Task ASuccess_IsRunOnlyOnce()
    {
        var adb = new PretendAdb((0, "ok\n"));

        await Adb.RunWithOneRetryAsync(adb.RunOnceAsync, Status, _ => { });

        Assert.Equal(1, adb.Runs);
    }

    [Theory]
    [InlineData(1, "* daemon not running; starting now at tcp:5037", 1, true)]
    [InlineData(1, "* DAEMON NOT RUNNING; starting now", 1, true)]
    [InlineData(1, "* daemon not running; starting now at tcp:5037", 2, false)] // only the first failure
    [InlineData(0, "* daemon not running; starting now at tcp:5037\n* daemon started successfully", 1, false)] // it worked: nothing to retry
    [InlineData(1, "adb: device offline", 1, false)]
    [InlineData(255, "error: closed", 1, false)]
    public void ShouldRetry_OnlyTheFirstFailureThatSaysDaemonNotRunning(int exitCode, string text, int attempt, bool expected)
    {
        Assert.Equal(expected, Adb.ShouldRetry(exitCode, text, attempt));
    }
}
