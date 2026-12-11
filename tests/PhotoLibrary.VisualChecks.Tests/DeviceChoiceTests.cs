using PhotoLibrary.VisualChecks;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Task 3.Ra: choosing one device with --device when a phone and an emulator are both connected, and starting the emulator.</summary>
public sealed class DeviceChoiceTests
{
    private const string PhoneAndEmulator = "List of devices attached\nDM9PU8JRDEEIBQOF\tdevice\nemulator-5554\tdevice\n\n";

    private static readonly string[] KnownChecks = ["3.1"];
    private static readonly string Pictures = Path.Combine(Path.GetTempPath(), "Pictures");

    [Fact]
    public void InstallForEmulator_AsksForTheX64Build_AndForAPhoneTheArm64Build()
    {
        // With a phone and an emulator connected, the build alone packs the phone's libraries (arm64) and the emulator's app aborts at start.
        Assert.Contains("-p:RuntimeIdentifier=android-x64", PhoneApp.InstallArguments("emulator-5554"));
        Assert.Contains("-p:RuntimeIdentifier=android-arm64", PhoneApp.InstallArguments("DM9PU8JRDEEIBQOF"));
        Assert.Contains("-p:AdbTarget=-s emulator-5554", PhoneApp.InstallArguments("emulator-5554"));
    }

    [Fact]
    public void PhoneAndEmulator_WithoutDevice_IsStillRefused()
    {
        var found = Adb.TryPickPhone(PhoneAndEmulator, out _, out var error);

        Assert.False(found);
        Assert.Contains("2 phones or emulators", error);
    }

    [Fact]
    public void NamedEmulator_IsPicked_EvenWithAPhoneConnected()
    {
        var found = Adb.TryPickPhone(PhoneAndEmulator, out var serial, out _, wanted: "emulator-5554");

        Assert.True(found);
        Assert.Equal("emulator-5554", serial);
    }

    [Fact]
    public void NamedPhone_IsPicked_EvenWithAnEmulatorConnected()
    {
        var found = Adb.TryPickPhone(PhoneAndEmulator, out var serial, out _, wanted: "DM9PU8JRDEEIBQOF");

        Assert.True(found);
        Assert.Equal("DM9PU8JRDEEIBQOF", serial);
    }

    [Fact]
    public void NamedDevice_ThatIsNotConnected_SaysWhichOnesAre()
    {
        var found = Adb.TryPickPhone(PhoneAndEmulator, out _, out var error, wanted: "emulator-5556");

        Assert.False(found);
        Assert.Contains("emulator-5556", error);
        Assert.Contains("DM9PU8JRDEEIBQOF", error);
    }

    [Fact]
    public void NamedDevice_WhenNothingIsConnected_SaysSo()
    {
        var found = Adb.TryPickPhone("List of devices attached\n\n", out _, out var error, wanted: "emulator-5554");

        Assert.False(found);
        Assert.Contains("no device is connected", error);
    }

    [Fact]
    public void NamedDevice_ThatIsOffline_SaysOffline()
    {
        var found = Adb.TryPickPhone("List of devices attached\nemulator-5554\toffline\n", out _, out var error, wanted: "emulator-5554");

        Assert.False(found);
        Assert.Contains("offline", error);
    }

    [Fact]
    public void NamedDevice_WithSpacesAround_StillMatches()
    {
        var found = Adb.TryPickPhone(PhoneAndEmulator, out var serial, out _, wanted: " emulator-5554 ");

        Assert.True(found);
        Assert.Equal("emulator-5554", serial);
    }

    [Fact]
    public void DeviceOption_IsRead()
    {
        var ok = VisualCheckOptions.TryParse(["--server", "http://x:1", "--check", "3.1", "--device", "emulator-5554"], KnownChecks, Pictures, out var options, out var error);

        Assert.True(ok, error);
        Assert.Equal("emulator-5554", options!.Device);
    }

    [Fact]
    public void NoDeviceOption_MeansNoDevice()
    {
        var ok = VisualCheckOptions.TryParse(["--server", "http://x:1", "--check", "3.1"], KnownChecks, Pictures, out var options, out _);

        Assert.True(ok);
        Assert.Null(options!.Device);
    }

    [Fact]
    public void DeviceVariable_IsUsed_WhenNoOptionIsGiven()
    {
        var ok = VisualCheckOptions.TryParse(["--server", "http://x:1", "--check", "3.1"], KnownChecks, Pictures, out var options, out _, deviceFromEnvironment: "ABC123");

        Assert.True(ok);
        Assert.Equal("ABC123", options!.Device);
    }

    [Fact]
    public void DeviceOption_WinsOverTheVariable()
    {
        var ok = VisualCheckOptions.TryParse(["--server", "http://x:1", "--check", "3.1", "--device", "emulator-5554"], KnownChecks, Pictures, out var options, out _, deviceFromEnvironment: "ABC123");

        Assert.True(ok);
        Assert.Equal("emulator-5554", options!.Device);
    }

    [Fact]
    public void EmulatorsInAdbList_AreFoundByTheirName()
    {
        var emulators = Emulator.EmulatorsIn(PhoneAndEmulator);

        var only = Assert.Single(emulators);
        Assert.Equal(("emulator-5554", "device"), only);
    }

    [Fact]
    public void EmulatorSerial_IsRecognised_AndARealPhoneIsNot()
    {
        Assert.True(Emulator.IsEmulator("emulator-5554"));
        Assert.False(Emulator.IsEmulator("DM9PU8JRDEEIBQOF"));
        Assert.Equal("10.0.2.2", Emulator.HostAddress);
    }

    [Fact]
    public void SpeedLimits_AreJudgedOnARealPhone_ButOnlyPrintedOnAnEmulator()
    {
        Assert.True(Emulator.IsTimeLimitJudged("DM9PU8JRDEEIBQOF"));
        Assert.False(Emulator.IsTimeLimitJudged("emulator-5554"));
    }

    [Fact]
    public void VirtualPhoneName_IsReadFromTheEmuAnswer()
    {
        Assert.Equal("PL_Pixel9_API36", Emulator.AvdNameFrom("PL_Pixel9_API36\r\nOK\r\n"));
    }

    [Theory]
    [InlineData("1\n", true)]
    [InlineData("", false)]
    [InlineData("0", false)]
    public void AndroidIsReady_OnlyWhenBootCompletedIsOne(string answer, bool expected)
    {
        Assert.Equal(expected, Emulator.BootCompleted(answer));
    }

    [Fact]
    public void EmulatorCommandLine_UsesQuickBoot_NeverSavesBySelf_AndHasNoWindowByDefault()
    {
        var arguments = Emulator.Arguments(showWindow: false);

        Assert.DoesNotContain("-no-snapshot", arguments);        // the Quick Boot snapshot may load
        Assert.DoesNotContain("-no-snapshot-load", arguments);
        Assert.Contains("-no-snapshot-save", arguments);         // but a snapshot is only saved by the check, from a clean boot
        Assert.Contains("-no-window", arguments);
        Assert.Equal("host", arguments[arguments.ToList().IndexOf("-gpu") + 1]); // the host graphics card stays
        Assert.Equal("PL_Pixel9_API36", arguments[arguments.ToList().IndexOf("-avd") + 1]);
    }

    [Fact]
    public void EmulatorCommandLine_ForAColdBoot_DoesNotLoadTheSnapshot()
    {
        Assert.Contains("-no-snapshot-load", Emulator.Arguments(showWindow: false, coldBoot: true));
        Assert.Contains("-no-snapshot-load", Emulator.CmdArguments(@"D:\e.exe", @"C:\e.log", showWindow: false, coldBoot: true));
    }

    [Theory]
    [InlineData(true, null, true)]
    [InlineData(true, "0", true)]
    [InlineData(true, "1", false)]   // PL_EMULATOR_COLD=1 asks for a cold start
    [InlineData(false, null, false)] // no snapshot yet: cold, then one is saved
    public void QuickBoot_IsTriedOnlyWhenASnapshotExistsAndNobodyAskedForAColdStart(bool snapshotExists, string? coldVariable, bool expected)
    {
        Assert.Equal(expected, Emulator.ShouldQuickBoot(snapshotExists, coldVariable));
    }

    [Fact]
    public void ASnapshot_IsOnlySavedFromAHealthyEmulator()
    {
        const string fine = "mCurrentFocus=Window{abc u0 com.google.android.apps.nexuslauncher/com.google.android.apps.nexuslauncher.NexusLauncherActivity}";
        const string hung = "mCurrentFocus=Window{abc u0 Application Not Responding: com.android.systemui}";

        Assert.True(Emulator.HealthyEnoughForSnapshot("1\n", fine));
        Assert.False(Emulator.HealthyEnoughForSnapshot("1\n", hung));
        Assert.False(Emulator.HealthyEnoughForSnapshot("", fine));
    }

    [Fact]
    public void TheSnapshotIsLookedForInTheVirtualPhonesFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-avd-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.False(Emulator.SnapshotExists(root));
            var folder = Path.Combine(root, "PL_Pixel9_API36.avd", "snapshots", "default_boot");
            Directory.CreateDirectory(folder);
            Assert.False(Emulator.SnapshotExists(root)); // an empty folder is not a snapshot
            File.WriteAllText(Path.Combine(folder, "snapshot.pb"), "x");
            Assert.True(Emulator.SnapshotExists(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void EmulatorCmdText_KeepsTheQuotesCmdNeeds_AndWritesALog()
    {
        var text = Emulator.CmdArguments(@"D:\Android\sdk\emulator\emulator.exe", @"C:\Temp\emulator.log", showWindow: false);

        Assert.StartsWith("/c \"\"D:\\Android\\sdk\\emulator\\emulator.exe\" -avd PL_Pixel9_API36", text);
        Assert.EndsWith("> \"C:\\Temp\\emulator.log\" 2>&1\"", text);
    }

    [Fact]
    public void EmulatorCommandLine_CanShowTheWindow()
    {
        Assert.DoesNotContain("-no-window", Emulator.Arguments(showWindow: true));
    }

    [Fact]
    public void VirtualPhone_IsTheAndroid16One_UnlessAnotherIsNamed()
    {
        Assert.Equal("PL_Pixel9_API36", Emulator.ChooseAvd(null));
        Assert.Equal("PL_Pixel9_API36", Emulator.ChooseAvd("  "));
        Assert.Equal("PL_Pixel5_API29", Emulator.ChooseAvd(" PL_Pixel5_API29 "));
    }
}
