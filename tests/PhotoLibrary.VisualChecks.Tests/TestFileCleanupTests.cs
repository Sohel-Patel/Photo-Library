namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// Gate 3.9c, attempt 7: a step of check 3.8 that aborted left its big test file on the phone, and the next backup sent it too. These tests
/// read the check's source (the check itself needs a phone) and prove that every step runs inside the clean-up, and that Part D judges only its own file.
/// </summary>
public class TestFileCleanupTests
{
    private static string Read(string file) =>
        File.ReadAllText(Path.Combine(RepoRoot(), "tools", "PhotoLibrary.VisualChecks", "Checks", file));

    [Fact]
    public void TheCleanUp_RunsInAFinallyBlock_AndTakesOffEveryFilePushedByTheStep()
    {
        var code = Read("PhoneBackupServiceCheck.cs");

        Assert.Contains("private async Task GuardTestFilesAsync(Func<Task> step, bool dropAlways = false)", code);
        var guard = code[code.IndexOf("private async Task GuardTestFilesAsync", StringComparison.Ordinal)..];
        guard = guard[..guard.IndexOf("/// <summary>Takes a big test file off", StringComparison.Ordinal)];
        Assert.Contains("finally", guard);
        Assert.Contains("_openFiles.Skip(mark)", guard); // only what THIS step pushed
        Assert.Contains("await DropAsync(file)", guard);
    }

    [Fact]
    public void EveryPushedFile_IsRemembered_AndForgottenWhenItIsDropped()
    {
        var code = Read("PhoneBackupServiceCheck.cs");

        var push = code[code.IndexOf("private async Task PushAsync", StringComparison.Ordinal)..];
        push = push[..push.IndexOf("private async Task GuardTestFilesAsync", StringComparison.Ordinal)];
        Assert.Contains("_openFiles.Add(file)", push);
        var drop = code[code.IndexOf("private async Task DropAsync", StringComparison.Ordinal)..];
        Assert.Contains("_openFiles.Remove(file)", drop[..300]);
    }

    [Theory]
    [InlineData("PhoneBackupServiceCheck.cs", "GuardTestFilesAsync(StepB1RunAndCompleteAsync)")]
    [InlineData("PhoneBackupServiceCheck.cs", "GuardTestFilesAsync(StepB2SecondRunAsync)")]
    [InlineData("PhoneBackupServiceCheck.cs", "GuardTestFilesAsync(StepB3StopFromTheNotificationAsync)")]
    [InlineData("PhoneBackupServiceCheck.cs", "GuardTestFilesAsync(StepB4BatteryAndWifiAsync)")]
    [InlineData("PhoneBackupServiceCheck.cs", "GuardTestFilesAsync(StepC1ScreenOffAndDozeAsync)")]
    [InlineData("PhoneBackupServiceCheck.cs", "GuardTestFilesAsync(StepC2SwipedAwayAsync)")]
    [InlineData("PhoneBackupServiceCheck.cs", "GuardTestFilesAsync(StepC3AndroidTimeLimitAsync)")]
    [InlineData("PhoneBackupAccessCheck.Tab.cs", "await GuardTestFilesAsync(step);")] // B5 to B11
    [InlineData("PhoneBackupAccessCheck.cs", "GuardTestFilesAsync(PartDAsync, dropAlways: true)")]
    [InlineData("PhoneBackupAccessCheck.cs", "GuardTestFilesAsync(PartRAsync)")]
    public void EveryStep_RunsInsideTheCleanUp(string file, string call)
    {
        Assert.Contains(call, Read(file));
    }

    [Fact]
    public void NoStepIsCalledOutsideTheCleanUp()
    {
        var code = Read("PhoneBackupServiceCheck.cs");

        foreach (var step in new[] { "StepB1RunAndCompleteAsync", "StepB2SecondRunAsync", "StepB3StopFromTheNotificationAsync", "StepB4BatteryAndWifiAsync", "StepC1ScreenOffAndDozeAsync", "StepC2SwipedAwayAsync", "StepC3AndroidTimeLimitAsync" })
        {
            Assert.DoesNotContain($"await {step}();", code);
        }
    }

    [Fact]
    public void PartD_JudgesOnlyItsOwnFile_FromTheServersLog_NotAllBytesOfThePort()
    {
        var code = Read("PhoneBackupAccessCheck.Final.cs");

        Assert.Contains("UploadLogReader.ForFile(_server!.ReadLog(), big.Size)", code);
        Assert.Contains("summary.WentOnFromItsSavedPlace", code);
        Assert.DoesNotContain("total <= big.Size", code);
        Assert.DoesNotContain("var total = lan.BytesToServer", code);
    }

    private static string RepoRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "PhotoLibrary.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("PhotoLibrary.slnx not found");
    }
}
