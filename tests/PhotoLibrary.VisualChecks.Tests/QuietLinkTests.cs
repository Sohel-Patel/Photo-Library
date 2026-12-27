using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Check 3.8 B4: waiting until the data that was already on its way has drained.</summary>
public sealed class QuietLinkTests
{
    /// <summary>A link that passes these bytes in each second (nothing after the last one).</summary>
    private static Task<(bool Quiet, long Drained, int Windows)> WaitAsync(Func<int, long> bytesInSecond)
    {
        long passed = 0;
        var second = 0;
        return QuietLink.WaitAsync(() => passed, _ =>
        {
            passed += bytesInSecond(second++);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task QueuedData_IsWaitedFor_UntilNothingComesAnyMore()
    {
        var result = await WaitAsync(second => second < 3 ? 1_500_000 : 0);

        Assert.Equal((true, 4_500_000L, 4), result);
    }

    [Fact]
    public async Task AnAppThatGoesOnSending_NeverCountsAsQuiet()
    {
        var result = await WaitAsync(_ => 100_000);

        Assert.False(result.Quiet);
        Assert.Equal(15, result.Windows);
    }

    [Fact]
    public async Task ASmallQuestionOfTheApp_IsQuiet()
    {
        Assert.True((await WaitAsync(_ => 600)).Quiet);
    }
}
