using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

public sealed class EmulatorAdbLimitTests
{
    [Fact]
    public async Task AnAdbCommandThatNeverAnswers_EndsAfterTheLimit()
    {
        var never = () => Emulator.WithinAsync(async token => { await Task.Delay(Timeout.Infinite, token); return ""; }, TimeSpan.FromMilliseconds(50), default);

        var error = await Assert.ThrowsAsync<VisualCheckException>(never);
        Assert.Contains("did not answer", error.Message);
    }

    [Fact]
    public async Task AnAnswerInTime_IsGivenBack() =>
        Assert.Equal("1", await Emulator.WithinAsync(_ => Task.FromResult("1"), TimeSpan.FromSeconds(5), default));
}
