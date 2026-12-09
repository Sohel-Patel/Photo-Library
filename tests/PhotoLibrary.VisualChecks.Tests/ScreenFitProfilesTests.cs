using PhotoLibrary.VisualChecks;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Check 3.R, the plain parts without a phone: the pretend phones, what is saved before a change, and how it is put back.</summary>
public sealed class ScreenFitProfilesTests
{
    [Fact]
    public void CheckList_Has3R_AndItsRestoreHelper_AndNeitherNeedsTheDevServer()
    {
        Assert.False(Assert.Single(CheckList.All, check => check.Name == "3.R").NeedsLogin);
        Assert.False(Assert.Single(CheckList.All, check => check.Name == "3.R-restore").NeedsLogin);
        Assert.Contains(StorageCopy.PrefixOfCheck3R, StorageCopy.KnownPrefixes);
    }

    [Fact]
    public void VerySmallPhone_IsAbout320DpWide()
    {
        Assert.Equal((320, 569), DeviceProfiles.P1.Dp);
    }

    [Fact]
    public void CommonPhoneOnItsSide_Is800By360Dp()
    {
        Assert.Equal((800, 360), DeviceProfiles.P7.Dp);
    }

    [Fact]
    public void BigTabletOnItsSide_Is1280By800Dp()
    {
        Assert.Equal((1280, 800), DeviceProfiles.P10Landscape.Dp);
    }

    [Fact]
    public void TheDeviceAsItIs_HasNoSizeToPromise_AndNeedsNoSettingChange()
    {
        Assert.Null(DeviceProfiles.P0.Dp);
        Assert.False(DeviceProfiles.P0.ChangesSettings);
        Assert.Empty(DeviceProfiles.SettingCommands(DeviceProfiles.P0));
        Assert.True(DeviceProfiles.P0Landscape.Landscape);
    }

    [Fact]
    public void VerySmallPhoneWithBigText_ChangesSizeDensityAndTextSize_InThatOrder()
    {
        var commands = DeviceProfiles.SettingCommands(DeviceProfiles.P2).Select(command => string.Join(' ', command)).ToList();

        Assert.Equal(["wm size 720x1280", "wm density 360", "settings put system font_scale 1.3"], commands);
    }

    [Fact]
    public void Rotation_IsOneOnItsSide_AndZeroUpright()
    {
        Assert.Equal(1, DeviceProfiles.RotationOf(DeviceProfiles.P8));
        Assert.Equal(0, DeviceProfiles.RotationOf(DeviceProfiles.P3));
    }

    [Fact]
    public void TheEmulatorRunsTheWholeList_ThePhoneTheShortOne()
    {
        Assert.Equal(13, DeviceProfiles.EmulatorList.Count);
        Assert.Equal(["P0", "P0L", "P1", "P2", "P4", "P7", "P9"], DeviceProfiles.PhoneList.Select(phone => phone.Name));
    }

    [Fact]
    public void OnlyNamedProfiles_AreKept_AndAnEmptyTextKeepsAll()
    {
        Assert.Equal(["P1", "P7"], DeviceProfiles.Only(DeviceProfiles.EmulatorList, "P1, p7").Select(phone => phone.Name));
        Assert.Equal(DeviceProfiles.EmulatorList.Count, DeviceProfiles.Only(DeviceProfiles.EmulatorList, "").Count);
    }

    [Fact]
    public void CameraAndNavigationVariants_RunWithNoList_OrWhenTheListSaysVariants()
    {
        Assert.True(DeviceProfiles.WantsVariants(null));
        Assert.True(DeviceProfiles.WantsVariants(""));
        Assert.True(DeviceProfiles.WantsVariants("P7, P8, Variants"));
        Assert.False(DeviceProfiles.WantsVariants("P1,P7"));
        Assert.Equal(["P7", "P8"], DeviceProfiles.Only(DeviceProfiles.EmulatorList, "P7,P8,variants").Select(phone => phone.Name));
    }

    // ---- reading what the phone says ----

    [Fact]
    public void WmSize_WithoutOverride_HasNoOverride()
    {
        Assert.Null(DeviceState.ParseSizeOverride("Physical size: 1080x2400\n"));
        Assert.Equal((1080, 2400), DeviceState.ParsePhysicalSize("Physical size: 1080x2400\n"));
    }

    [Fact]
    public void WmSize_WithOverride_GivesTheOverride()
    {
        Assert.Equal("720x1280", DeviceState.ParseSizeOverride("Physical size: 1080x2400\nOverride size: 720x1280\n"));
        Assert.Equal("360", DeviceState.ParseDensityOverride("Physical density: 480\nOverride density: 360\n"));
    }

    [Theory]
    [InlineData("1.0\n", "1.0")]
    [InlineData("null\n", null)]
    [InlineData("", null)]
    public void SettingsGet_NullAndEmpty_MeanTheSettingDoesNotExist(string said, string? expected)
    {
        Assert.Equal(expected, DeviceState.ParseSetting(said));
    }

    [Fact]
    public void OverlayList_KeepsOnlyCameraAndNavigationOverlays_AndKnowsWhichAreOn()
    {
        const string said = """
            com.android.systemui
            [x] com.android.internal.systemui.navbar.gestural
            [ ] com.android.internal.systemui.navbar.threebutton
            [ ] com.android.internal.display.cutout.emulation.hole
            [x] com.android.theme.icon_pack.circular.android
            """;

        var (known, enabled) = DeviceState.ParseOverlays(said);

        Assert.Equal(3, known.Count);
        Assert.Equal(["com.android.internal.systemui.navbar.gestural"], enabled);
    }

    // ---- putting the device back ----

    private static DeviceState Original() => new()
    {
        Serial = "DM9PU8JRDEEIBQOF",
        SizeOverride = null,
        DensityOverride = null,
        FontScale = "1.0",
        AccelerometerRotation = "0",
        UserRotation = "0",
        KnownOverlays = ["a.cutout.emulation.hole", "a.navbar.gestural"],
        EnabledOverlays = ["a.navbar.gestural"],
        ZenMode = "1",
        StayOn = "7",
    };

    [Fact]
    public void Restore_OfADeviceThatChangedNothing_SendsNoCommand_BecauseColorOsRefusesEvenAHarmlessOne()
    {
        var same = Original();

        Assert.Empty(same.RestoreCommands(same with { }));
    }

    [Fact]
    public void Restore_WhenNoSizeOfYourOwnWasSet_ResetsTheSize_NotSetsOne()
    {
        var changed = Original() with { SizeOverride = "720x1280", DensityOverride = "360", FontScale = "1.3" };

        var commands = Original().RestoreCommands(changed).Select(command => string.Join(' ', command)).ToList();

        Assert.Contains("wm size reset", commands);
        Assert.Contains("wm density reset", commands);
        Assert.Contains("settings put system font_scale 1.0", commands);
    }

    [Fact]
    public void Baseline_UsesThePhysicalSizeAndDensity_EvenWhenAnOverrideIsAlreadySet()
    {
        var baseline = Original().WithPhysicalDisplay(
            "Physical size: 1080x2424\nOverride size: 1200x1920\n",
            "Physical density: 420\nOverride density: 320\n");

        Assert.Null(baseline.SizeOverride);
        Assert.Null(baseline.DensityOverride);
        Assert.Equal("1080x2424", baseline.PhysicalSize);
        Assert.Equal("420", baseline.PhysicalDensity);
        Assert.Equal("1200x1920", baseline.SizeOverrideAtStart);
        Assert.Equal("320", baseline.DensityOverrideAtStart);
    }

    [Fact]
    public void Baseline_WithAnOverrideAtStart_WarnsAndSaysWhatItWillRestoreTo()
    {
        var baseline = Original().WithPhysicalDisplay(
            "Physical size: 1080x2424\nOverride size: 1200x1920\n",
            "Physical density: 420\nOverride density: 320\n");

        var warnings = baseline.StartWarnings();

        Assert.Equal(2, warnings.Count);
        Assert.Contains("1200x1920", warnings[0]);
        Assert.Contains("physical size (1080x2424)", warnings[0]);
        Assert.Contains("physical density (420)", warnings[1]);
    }

    [Fact]
    public void Baseline_OfADeviceWithoutOverrides_HasNoWarning()
    {
        var baseline = Original().WithPhysicalDisplay("Physical size: 1080x2400\n", "Physical density: 480\n");

        Assert.Empty(baseline.StartWarnings());
        Assert.Null(baseline.SizeOverrideAtStart);
    }

    [Fact]
    public void Restore_AfterABaselineThatFoundAnOverride_ResetsToPhysical_NotToTheOverride()
    {
        var baseline = Original().WithPhysicalDisplay("Physical size: 1080x2424\nOverride size: 1200x1920\n", "Physical density: 420\nOverride density: 320\n");
        var working = baseline with { SizeOverride = "720x1280", DensityOverride = "360" };

        var commands = baseline.RestoreCommands(working).Select(command => string.Join(' ', command)).ToList();

        Assert.Contains("wm size reset", commands);
        Assert.Contains("wm density reset", commands);
        Assert.DoesNotContain(commands, command => command.Contains("1200x1920", StringComparison.Ordinal));
    }

    [Fact]
    public void Restore_OfAnOverrideThatWasLeftBehindOnAPhysicalBaseline_IsReset_AndTheComparisonSeesIt()
    {
        var baseline = Original().WithPhysicalDisplay("Physical size: 1080x2424\n", "Physical density: 420\n");
        var stillOverridden = baseline with { SizeOverride = "1200x1920" };

        Assert.Contains("wm size reset", baseline.RestoreCommands(stillOverridden).Select(command => string.Join(' ', command)));
        Assert.Single(baseline.DifferencesTo(stillOverridden));
    }

    [Fact]
    public void Restore_AFontScaleThatDidNotExist_IsDeleted_NotSetTo1()
    {
        var mine = Original() with { FontScale = null };
        var changed = mine with { FontScale = "2.0" };

        var commands = mine.RestoreCommands(changed).Select(command => string.Join(' ', command)).ToList();

        Assert.Contains("settings delete system font_scale", commands);
    }

    [Fact]
    public void Restore_PutsTheWayUpBack_AndTheCameraAndNavigationSwitches()
    {
        var changed = Original() with
        {
            UserRotation = "1",
            EnabledOverlays = ["a.cutout.emulation.hole"],
            ZenMode = "2",
        };

        var commands = Original().RestoreCommands(changed).Select(command => string.Join(' ', command)).ToList();

        Assert.Contains("cmd window user-rotation lock 0", commands);
        Assert.Contains("cmd overlay disable a.cutout.emulation.hole", commands);
        Assert.Contains("cmd overlay enable a.navbar.gestural", commands);
        Assert.Contains("cmd notification set_dnd priority", commands);
    }

    [Fact]
    public void AutoRotateOn_IsPutBackAsFree()
    {
        var turning = Original() with { AccelerometerRotation = "1" };
        var changed = turning with { AccelerometerRotation = "0", UserRotation = "1" };

        Assert.Contains("cmd window user-rotation free", turning.RestoreCommands(changed).Select(command => string.Join(' ', command)));
    }

    [Fact]
    public void AutoRotateOn_TheOldWayUpIsLockedFirst_ThenFreed()
    {
        // Seen on the emulator: "free" alone left user_rotation at 1, and the restore failed.
        var turning = Original() with { AccelerometerRotation = "1", UserRotation = "0" };
        var changed = turning with { AccelerometerRotation = "0", UserRotation = "1" };

        var commands = turning.RestoreCommands(changed).Select(command => string.Join(' ', command)).ToList();

        var lockAt = commands.IndexOf("cmd window user-rotation lock 0");
        var freeAt = commands.IndexOf("cmd window user-rotation free");
        Assert.True(lockAt >= 0 && freeAt > lockAt, string.Join(" | ", commands));
    }

    [Fact]
    public void Differences_AreEmpty_WhenAllIsBack_AndNameEachThingThatIsNot()
    {
        Assert.Empty(Original().DifferencesTo(Original() with { FontScale = "1" })); // "1" and "1.0" are the same text size

        var differences = Original().DifferencesTo(Original() with { DensityOverride = "360", UserRotation = "1" });

        Assert.Equal(2, differences.Count);
        Assert.Contains(differences, difference => difference.StartsWith("density override", StringComparison.Ordinal));
        Assert.Contains(differences, difference => difference.StartsWith("rotation", StringComparison.Ordinal));
    }

    [Fact]
    public void TheStateFile_KeepsEverything_WhenWrittenAndReadAgain()
    {
        var back = DeviceState.FromJson(Original().ToJson());

        Assert.NotNull(back);
        Assert.Empty(Original().DifferencesTo(back));
        Assert.Equal(Original().KnownOverlays, back.KnownOverlays);
        Assert.Null(DeviceState.FromJson("this is not json"));
    }

    [Fact]
    public void TheStateFileName_HasNoCharactersThatAFileCannotHave()
    {
        Assert.Equal("emulator-5554.json", DeviceState.FileNameFor("emulator-5554"));
        Assert.Equal("192_168_1_5_5555.json", DeviceState.FileNameFor("192.168.1.5:5555"));
    }
}
