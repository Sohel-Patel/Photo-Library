using PhotoLibrary.VisualChecks.Checks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The rules of check 5.1 that need no phone and no browser.</summary>
public sealed class SelectPhotosCheckTests
{
    [Theory]
    [InlineData(null, null, "A")]
    [InlineData(null, "emulator-5554", "B")]
    [InlineData("a, b", "emulator-5554", "A,B")]
    public void Parts_FitTheDevice(string? variable, string? device, string expected) =>
        Assert.Equal(expected, string.Join(",", SelectPhotosCheck.ChooseParts(variable, device)));

    [Fact]
    public void Parts_ThatDoNotExist_AreAnError() => Assert.Throws<VisualCheckException>(() => SelectPhotosCheck.ChooseParts("C", null));

    [Fact]
    public void OnlyVibrationsAfterTheLongPressBegan_AreCounted()
    {
        const string dump = """
              Previous vibrations for usage TOUCH:
                startTime: 12-28 09:16:01.420, endTime: 12-28 09:16:01.487, durationMs: 68, status: finished
                startTime: 12-28 09:16:10.651, endTime: 12-28 09:16:10.717, durationMs: 66, status: finished
            """;

        Assert.Equal(1, SelectPhotosCheck.VibrationsSince(dump, "12-28 09:16:05.000"));
        Assert.Equal(0, SelectPhotosCheck.VibrationsSince(dump, "12-28 09:17:00.000"));
    }

    [Fact]
    public void Vibrations_OfLastYear_AreNotCounted_AfterNewYear()
    {
        const string dump = """
            startTime: 12-31 23:59:50.000, endTime: 12-31 23:59:50.066, durationMs: 66, status: finished
            startTime: 01-02 09:30:10.000, endTime: 01-02 09:30:10.066, durationMs: 66, status: finished
            """;

        Assert.Equal(1, SelectPhotosCheck.VibrationsSince(dump, "01-02 09:30:00.000"));
        Assert.Equal(2, SelectPhotosCheck.VibrationsSince(dump, "12-31 23:59:00.000"));
    }
}
