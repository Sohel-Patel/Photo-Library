using System.Text.Json;
using ImageMagick;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// Task 3.3f-2: the two-finger pinch for the phone check (Android's <c>uinput</c> tool) and the "how sharp is this screenshot" number.
/// None of this needs a phone: the script is only text, and the sharpness is worked out from pictures made here.
/// </summary>
public sealed class PhoneTouchTests
{
    private static readonly PhoneTouch.Pinch Plan = new(DisplayWidth: 1080, DisplayHeight: 2340, CenterX: 540, CenterY: 1200, StartGap: 200, EndGap: 800, Steps: 6, StepMs: 16, HoldMs: 2500);

    private static List<JsonElement> Commands(string script) =>
        [.. script.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonDocument.Parse(line).RootElement.Clone())];

    // The "inject" commands: each is a list of numbers, three per event (type, code, value).
    private static List<int[]> Injected(string script) =>
        [.. Commands(script).Where(command => command.GetProperty("command").GetString() == "inject")
            .Select(command => command.GetProperty("events").EnumerateArray().Select(number => number.GetInt32()).ToArray())];

    // (x of finger 0, x of finger 1, y of both) in one frame.
    private static (int X0, int X1, int Y) Fingers(int[] frame)
    {
        int? x0 = null, x1 = null, y = null, slot = null;
        for (var i = 0; i < frame.Length; i += 3)
        {
            var (type, code, value) = (frame[i], frame[i + 1], frame[i + 2]);
            if (type == 3 && code == 47)
            {
                slot = value;
            }
            else if (type == 3 && code == 53)
            {
                _ = slot == 0 ? x0 = value : x1 = value;
            }
            else if (type == 3 && code == 54)
            {
                y = value;
            }
        }

        return (x0!.Value, x1!.Value, y!.Value);
    }

    [Fact]
    public void Script_IsOneJsonObjectPerLine_NotAnArray()
    {
        // The first version of this check wrapped the commands in [ ... ]: uinput answered "Error reading in object".
        var script = PhoneTouch.PinchScript(Plan);

        Assert.StartsWith("{", script);
        Assert.All(Commands(script), command => Assert.Equal(JsonValueKind.Object, command.ValueKind));
    }

    [Fact]
    public void Script_MakesATouchScreenThatCoversTheWholeScreen()
    {
        var register = Commands(PhoneTouch.PinchScript(Plan))[0];

        Assert.Equal("register", register.GetProperty("command").GetString());
        var maximums = register.GetProperty("abs_info").EnumerateArray()
            .ToDictionary(info => info.GetProperty("code").GetInt32(), info => info.GetProperty("info").GetProperty("maximum").GetInt32());
        Assert.Equal(1079, maximums[53]); // x: 1 unit = 1 pixel, so a point on the screen is the same number in the script
        Assert.Equal(2339, maximums[54]);
        Assert.Equal(9, maximums[47]);    // slots: room for several fingers
    }

    [Fact]
    public void Script_WaitsForTheTouchScreenToExist_BeforeAnyFingerGoesDown()
    {
        var commands = Commands(PhoneTouch.PinchScript(Plan));

        Assert.Equal("delay", commands[1].GetProperty("command").GetString());
        Assert.Equal(PhoneTouch.SetUpMs, commands[1].GetProperty("duration").GetInt32());
        Assert.Equal("inject", commands[2].GetProperty("command").GetString());
    }

    [Fact]
    public void TwoFingers_GoDownTogether_AroundThePoint_AndPressTheTouchScreen()
    {
        var down = Injected(PhoneTouch.PinchScript(Plan))[0];

        Assert.Equal((440, 640, 1200), Fingers(down)); // 200 px apart, the middle at 540
        Assert.Contains((330, 1), Pairs(down)); // BTN_TOUCH goes down with the first frame
    }

    [Fact]
    public void TheFingers_MoveApartInEqualSteps_AndStayCentred()
    {
        var frames = Injected(PhoneTouch.PinchScript(Plan));
        var gaps = frames.Take(1 + Plan.Steps).Select(frame => Fingers(frame)).Select(f => f.X1 - f.X0).ToList();

        Assert.Equal([200, 300, 400, 500, 600, 700, 800], gaps);
        Assert.All(frames.Take(1 + Plan.Steps), frame =>
        {
            var (x0, x1, y) = Fingers(frame);
            Assert.Equal(540, (x0 + x1) / 2);
            Assert.Equal(1200, y);
        });
    }

    [Fact]
    public void Fingers_MayAlsoMoveTogether()
    {
        var script = PhoneTouch.PinchScript(Plan with { StartGap = 600, EndGap = 60 });
        var gaps = Injected(script).Take(1 + Plan.Steps).Select(frame => Fingers(frame)).Select(f => f.X1 - f.X0).ToList();

        Assert.Equal(600, gaps[0]);
        Assert.Equal(60, gaps[^1]);
        Assert.True(gaps.Zip(gaps.Skip(1)).All(pair => pair.Second < pair.First));
    }

    [Fact]
    public void BothFingers_StayOnTheScreenForTheHoldTime_ThenLift()
    {
        var commands = Commands(PhoneTouch.PinchScript(Plan));
        var lift = Injected(PhoneTouch.PinchScript(Plan))[^1];

        // The last three commands are: the hold, the lift (both fingers get tracking id -1, BTN_TOUCH is released), a short wait.
        var holdIndex = commands.Count - 3;
        Assert.Equal("delay", commands[holdIndex].GetProperty("command").GetString());
        Assert.Equal(Plan.HoldMs, commands[holdIndex].GetProperty("duration").GetInt32());
        Assert.Equal(2, Pairs(lift).Count(pair => pair == (57, -1)));
        Assert.Contains((330, 0), Pairs(lift));
    }

    [Fact]
    public void APinchWithNoStepsOrTouchingFingers_IsRefused()
    {
        Assert.Throws<ArgumentException>(() => PhoneTouch.PinchScript(Plan with { Steps = 0 }));
        Assert.Throws<ArgumentException>(() => PhoneTouch.PinchScript(Plan with { StartGap = 0 }));
    }

    [Theory]
    [InlineData(36, PhoneTouch.PinchMethod.RealFingers)]          // Samsung Galaxy S21 FE, Android 16
    [InlineData(34, PhoneTouch.PinchMethod.RealFingers)]          // Android 14 is the first with uinput
    [InlineData(33, PhoneTouch.PinchMethod.DebugLinkTouchEvents)] // Oppo F19 Pro+, Android 13
    [InlineData(29, PhoneTouch.PinchMethod.DebugLinkTouchEvents)] // Android 10, the lowest the app supports
    public void ThePinchMethod_DependsOnTheAndroidVersion(int apiLevel, PhoneTouch.PinchMethod expected)
    {
        Assert.Equal(expected, PhoneTouch.ChoosePinchMethod(apiLevel));
    }

    [Theory]
    [InlineData("link", 36, PhoneTouch.PinchMethod.DebugLinkTouchEvents)]
    [InlineData("real", 33, PhoneTouch.PinchMethod.RealFingers)]
    [InlineData(" LINK ", 36, PhoneTouch.PinchMethod.DebugLinkTouchEvents)]
    [InlineData("nonsense", 33, PhoneTouch.PinchMethod.DebugLinkTouchEvents)]
    [InlineData("", 36, PhoneTouch.PinchMethod.RealFingers)]
    public void TheEnvironmentSwitch_CanForceOneMethod(string forced, int apiLevel, PhoneTouch.PinchMethod expected)
    {
        Assert.Equal(expected, PhoneTouch.ChoosePinchMethod(apiLevel, forced));
    }

    [Fact]
    public void TheFingerGaps_GoInEqualStepsAndEndExactlyAtTheEndGap()
    {
        Assert.Equal([300, 400, 500, 600], PhoneTouch.GapsOf(200, 600, 4));
        Assert.Equal([150, 100, 50], PhoneTouch.GapsOf(200, 50, 3)); // closing together works too
    }

    [Fact]
    public void BothPinchMethods_UseTheSameGaps()
    {
        // Plan A (the uinput script) and Plan B (touch events through the debug link) must move the fingers the same way.
        var fromScript = Injected(PhoneTouch.PinchScript(Plan)).Skip(1).Take(Plan.Steps).Select(frame => { var f = Fingers(frame); return f.X1 - f.X0; }).ToArray();

        Assert.Equal(PhoneTouch.GapsOf(Plan.StartGap, Plan.EndGap, Plan.Steps), fromScript);
    }

    // (code, value) of every event with type 3 (ABS) or 1 (KEY): enough to see tracking ids and BTN_TOUCH.
    private static List<(int Code, int Value)> Pairs(int[] frame)
    {
        var pairs = new List<(int, int)>();
        for (var i = 0; i < frame.Length; i += 3)
        {
            pairs.Add((frame[i + 1], frame[i + 2]));
        }

        return pairs;
    }

    // ----- Reading what the phone says -----

    [Theory]
    [InlineData("Physical size: 1080x2340\n", 1080, 2340)]
    [InlineData("Physical size: 1080x2340\nOverride size: 720x1560\n", 720, 1560)]
    public void DisplaySize_IsReadFromWmSize(string text, int width, int height)
    {
        Assert.Equal((width, height), PhoneTouch.DisplaySize(text));
    }

    [Fact]
    public void DisplaySize_WithNothingToRead_IsNull()
    {
        Assert.Null(PhoneTouch.DisplaySize("error: no devices"));
    }

    [Fact]
    public void TotalMemory_IsReadFromMeminfo_NewAndOldStyle()
    {
        Assert.Equal(412345, PhoneTouch.TotalMemoryKb("Applications Memory Usage (in Kilobytes):\n TOTAL PSS:   412345            TOTAL RSS:   500000      TOTAL SWAP PSS:        0\n"));
        Assert.Equal(98765, PhoneTouch.TotalMemoryKb("  Native Heap    10  20\n        TOTAL    98765    55  66  77\n"));
        Assert.Null(PhoneTouch.TotalMemoryKb("No process found for: com.suhel.photos"));
    }

    // ----- How sharp a picture is -----

    [Fact]
    public void AFlatPicture_HasNoSharpness()
    {
        Assert.Equal(0, ImageSharpness.Score(new byte[10 * 10], 10, 10));
    }

    [Fact]
    public void AnEdge_IsSharperThanASoftRamp()
    {
        // The same step from dark to light: all at once (an edge), or spread over many pixels (a stretched, blurry picture).
        var edge = new byte[20 * 4];
        var ramp = new byte[20 * 4];
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 20; x++)
            {
                edge[(y * 20) + x] = (byte)(x < 10 ? 0 : 200);
                ramp[(y * 20) + x] = (byte)Math.Clamp((x - 5) * 20, 0, 200);
            }
        }

        Assert.True(ImageSharpness.Score(edge, 20, 4) > ImageSharpness.Score(ramp, 20, 4) * 2);
    }

    [Fact]
    public void ABlurredScreenshot_ScoresLowerThanTheSharpOne()
    {
        // Real pictures, made here: a pattern with detail, and the same pattern blurred.
        var rgb = new byte[200 * 200 * 3];
        for (var pixel = 0; pixel < 200 * 200; pixel++)
        {
            var value = (byte)((pixel % 200) % 8 < 4 ? 0 : 255); // stripes, 4 pixels black, 4 pixels white
            rgb[(pixel * 3)] = rgb[(pixel * 3) + 1] = rgb[(pixel * 3) + 2] = value;
        }

        using var sharp = new MagickImage(rgb, new PixelReadSettings(200, 200, StorageType.Char, PixelMapping.RGB));

        using var blurred = sharp.Clone();
        blurred.Blur(0, 3);

        var sharpScore = ImageSharpness.ScoreOfCrop(sharp.ToByteArray(MagickFormat.Png), 20, 20, 160, 160);
        var blurredScore = ImageSharpness.ScoreOfCrop(blurred.ToByteArray(MagickFormat.Png), 20, 20, 160, 160);

        Assert.True(sharpScore > blurredScore * 3, $"sharp {sharpScore:0.0} vs blurred {blurredScore:0.0}");
    }

    [Fact]
    public void ACropThatReachesPastThePicture_IsCutToTheEdge()
    {
        using var picture = new MagickImage(MagickColors.Gray, 50, 50);

        var score = ImageSharpness.ScoreOfCrop(picture.ToByteArray(MagickFormat.Png), 30, 30, 500, 500);

        Assert.Equal(0, score);
    }
}
