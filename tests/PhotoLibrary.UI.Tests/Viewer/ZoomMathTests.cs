using Jint;
using Jint.Native;
using PhotoLibrary.UI.Tests.Styles;

namespace PhotoLibrary.UI.Tests.Viewer;

/// <summary>
/// Task 3.3f-2: the maths of the zoom, in <c>viewer-zoom.js</c>. They are plain functions, so Jint (a JavaScript engine for .NET) runs
/// the real file here, with no browser. (Which fingers and events start a pinch is in viewer.js, and is tried on a computer and on the
/// phone by checks 2.5 and 3.3.)
/// A zoom is <c>{ s, x, y }</c>: a point <c>p</c> of the picture area goes to <c>s * p + (x, y)</c>. The test stage is 360 x 700 px
/// (a phone); a portrait photo (3:4) is 360 x 480 on it, a landscape photo (3:2) is 360 x 240.
/// </summary>
public sealed class ZoomMathTests
{
    private static readonly Size Stage = new(360, 700);

    private readonly Engine _engine = new();
    private readonly JsValue _rules;

    public ZoomMathTests()
    {
        _engine.Modules.Add("rules", RepoFiles.Read("src", "PhotoLibrary.UI", "wwwroot", "js", "viewer-zoom.js"));
        _rules = _engine.Modules.Import("rules");
    }

    private sealed record Size(double Width, double Height);

    private sealed record Zoom(double S, double X, double Y);

    private JsValue Js(object value) => JsValue.FromObject(_engine, value);

    private JsValue Call(string name, params object[] arguments) =>
        _rules.AsObject().Get(name).Call([.. arguments.Select(argument => argument is JsValue js ? js : Js(argument))]);

    private double Number(string name) => _rules.AsObject().Get(name).AsNumber();

    private static Zoom ToZoom(JsValue value) =>
        new(value.AsObject().Get("s").AsNumber(), value.AsObject().Get("x").AsNumber(), value.AsObject().Get("y").AsNumber());

    private static object Plain(Zoom zoom) => new { s = zoom.S, x = zoom.X, y = zoom.Y };

    private static object Plain(Size size) => new { width = size.Width, height = size.Height };

    private Size FitBox(int imageWidth, int imageHeight)
    {
        var box = Call("fitBox", Plain(Stage), imageWidth, imageHeight).AsObject();
        return new Size(Math.Round(box.Get("width").AsNumber(), 6), Math.Round(box.Get("height").AsNumber(), 6));
    }

    private Size Portrait => FitBox(3000, 4000);

    private Size Landscape => FitBox(3000, 2000);

    private Zoom ClampPan(Zoom zoom, Size box) => ToZoom(Call("clampPan", Plain(zoom), Plain(Stage), Plain(box)));

    private static void AssertClose(double expected, double actual) => Assert.InRange(actual, expected - 0.001, expected + 0.001);

    private static void AssertZoom(Zoom expected, Zoom actual)
    {
        AssertClose(expected.S, actual.S);
        AssertClose(expected.X, actual.X);
        AssertClose(expected.Y, actual.Y);
    }

    // ----- The size of a picture on the screen -----

    [Fact]
    public void FitBox_FitsTheWholePicture_InsideTheStage()
    {
        Assert.Equal(new Size(360, 480), Portrait);   // 3:4: the width is the limit
        Assert.Equal(new Size(360, 240), Landscape);  // 3:2: the width is the limit
        Assert.Equal(new Size(100, 700), FitBox(100, 700)); // a tall, thin picture: the height is the limit
    }

    // ----- Pinch -----

    [Fact]
    public void Pinch_FingersMoveApart_ZoomsInAndTheMiddlePointStaysUnderTheFingers()
    {
        var start = new { zoom = Plain(new Zoom(1, 0, 0)), centerX = 180.0, centerY = 350.0, distance = 100.0 };
        var now = new { centerX = 180.0, centerY = 350.0, distance = 200.0 };

        var result = ToZoom(Call("pinch", start, now));

        Assert.Equal(2, result.S);
        AssertZoom(new Zoom(2, -180, -350), result); // the middle of the stage is still in the middle
    }

    [Fact]
    public void Pinch_TheSamePointOfThePictureStaysBetweenTheFingers_EvenWhenTheyMoveAndTheZoomAlreadyHasAnOffset()
    {
        var before = new Zoom(1.5, -40, -20);
        var start = new { zoom = Plain(before), centerX = 100.0, centerY = 300.0, distance = 120.0 };
        var now = new { centerX = 150.0, centerY = 280.0, distance = 240.0 };
        var pointX = (100 - before.X) / before.S; // the point of the picture that was between the fingers
        var pointY = (300 - before.Y) / before.S;

        var result = ToZoom(Call("pinch", start, now));

        Assert.Equal(3, result.S);
        AssertClose(150, (result.S * pointX) + result.X);
        AssertClose(280, (result.S * pointY) + result.Y);
    }

    [Fact]
    public void Pinch_MayGoALittlePastBothEnds_WhileTheFingersAreDown_ButNotFarBeyond()
    {
        var start = new { zoom = Plain(new Zoom(1, 0, 0)), centerX = 180.0, centerY = 350.0, distance = 100.0 };

        var tooFarIn = ToZoom(Call("pinch", start, new { centerX = 180.0, centerY = 350.0, distance = 1000.0 }));
        var tooFarOut = ToZoom(Call("pinch", start, new { centerX = 180.0, centerY = 350.0, distance = 10.0 }));

        Assert.Equal(5, tooFarIn.S);
        Assert.Equal(0.7, tooFarOut.S);
    }

    [Fact]
    public void Settle_WhenTheFingersLift_TheZoomEndsBetweenOneAndFour()
    {
        var tooBig = ToZoom(Call("settle", Plain(new Zoom(5, -700, -1400)), Plain(Stage), Plain(Portrait), 180.0, 350.0));
        var tooSmall = ToZoom(Call("settle", Plain(new Zoom(0.7, 50, 80)), Plain(Stage), Plain(Portrait), 180.0, 350.0));
        var inBetween = ToZoom(Call("settle", Plain(new Zoom(2.5, -270, -400)), Plain(Stage), Plain(Portrait), 180.0, 350.0));

        Assert.Equal(4, tooBig.S);
        AssertZoom(new Zoom(1, 0, 0), tooSmall); // back to normal size, in the middle
        Assert.Equal(2.5, inBetween.S);            // nothing to fix
    }

    // ----- Pan -----

    [Fact]
    public void Pan_StopsWhereThePicturesEdgeMeetsTheScreensEdge()
    {
        var portrait = Portrait; // 360 x 480 on a 360 x 700 stage; at 2x it is 720 x 960

        // Sideways: the picture is twice as wide as the stage, so it can move 360 px in all.
        AssertClose(0, ClampPan(new Zoom(2, 500, -300), portrait).X);
        AssertClose(-360, ClampPan(new Zoom(2, -1000, -300), portrait).X);

        // Up and down: 960 px tall on a 700 px stage, and it starts 110 px (x 2) below the top of the stage.
        AssertClose(-220, ClampPan(new Zoom(2, -100, 0), portrait).Y);
        AssertClose(-480, ClampPan(new Zoom(2, -100, -1000), portrait).Y);
    }

    [Fact]
    public void Pan_ACloseDragIsNotChanged()
    {
        AssertZoom(new Zoom(2, -100, -300), ClampPan(new Zoom(2, -100, -300), Portrait));
    }

    [Fact]
    public void NoPan_AtNormalSize()
    {
        AssertZoom(new Zoom(1, 0, 0), ClampPan(new Zoom(1, 50, 30), Portrait));
        AssertZoom(new Zoom(1, 0, 0), ClampPan(new Zoom(1, -80, -90), Landscape));
    }

    [Fact]
    public void ZoomedPictureThatIsStillSmallerThanTheScreenInOneDirection_StaysInTheMiddleThere()
    {
        // A landscape photo is 360 x 240; at 2x it is 720 x 480: wider than the stage, but not taller than 700 px.
        var result = ClampPan(new Zoom(2, -100, 0), Landscape);

        AssertClose(-100, result.X);
        AssertClose(-350, result.Y); // 350 * (1 - 2): the middle of the stage stays the middle of the picture
    }

    // ----- Double tap -----

    [Fact]
    public void DoubleTap_AtNormalSize_ZoomsToFillTheScreen_ButAtLeastTwoTimes()
    {
        // 360 x 480 on 360 x 700 would need 1.46x to fill the screen: it zooms 2x. 360 x 240 needs 2.92x.
        Assert.Equal(2, Call("doubleTapScale", Plain(Stage), Plain(Portrait)).AsNumber());
        AssertClose(700.0 / 240, Call("doubleTapScale", Plain(Stage), Plain(Landscape)).AsNumber());
    }

    [Fact]
    public void DoubleTap_NeverZoomsPastTheMost()
    {
        var panorama = FitBox(3000, 700); // 360 x 84: filling the screen would need 8.3x

        Assert.Equal(4, Call("doubleTapScale", Plain(Stage), Plain(panorama)).AsNumber());
    }

    [Fact]
    public void DoubleTap_ZoomsInAroundTheTappedPoint()
    {
        var result = ToZoom(Call("doubleTapZoom", Plain(new Zoom(1, 0, 0)), Plain(Stage), Plain(Portrait), 180.0, 350.0));

        Assert.Equal(2, result.S);
        AssertClose(180, (result.S * 180) + result.X); // the tapped point has not moved
        AssertClose(350, (result.S * 350) + result.Y);
    }

    [Fact]
    public void DoubleTap_NearAnEdge_StillLeavesNoBlackBesideThePicture()
    {
        var result = ToZoom(Call("doubleTapZoom", Plain(new Zoom(1, 0, 0)), Plain(Stage), Plain(Portrait), 5.0, 5.0));

        AssertZoom(new Zoom(2, -5, -220), result); // sideways the corner stays under the finger; up and down the picture stops at its top edge
    }

    [Fact]
    public void DoubleTap_WhenZoomedIn_GoesBackToNormalSize()
    {
        var result = ToZoom(Call("doubleTapZoom", Plain(new Zoom(2.7, -100, -200)), Plain(Stage), Plain(Portrait), 100.0, 100.0));

        AssertZoom(new Zoom(1, 0, 0), result);
    }

    // ----- Ctrl + wheel -----

    [Fact]
    public void Wheel_UpZoomsIn_DownZoomsOut_AndOneEventNeverChangesItByMoreThanOneAndAHalf()
    {
        var up = Call("wheelFactor", -4.0, 0).AsNumber();
        var down = Call("wheelFactor", 4.0, 0).AsNumber();
        var oneNotch = Call("wheelFactor", -100.0, 0).AsNumber();
        var oneNotchOfLines = Call("wheelFactor", -3.0, 1).AsNumber();

        Assert.InRange(up, 1.01, 1.5);
        Assert.InRange(down, 1 / 1.5, 0.99);
        Assert.Equal(1.5, oneNotch);
        Assert.Equal(1.5, oneNotchOfLines);
    }

    [Fact]
    public void ZoomAround_KeepsThePointUnderTheMouse()
    {
        var result = ToZoom(Call("zoomAround", Plain(new Zoom(1.5, -40, -20)), 3.0, 120.0, 250.0));

        AssertClose(120, (((120 + 40) / 1.5) * 3) + result.X);
        AssertClose(250, (((250 + 20) / 1.5) * 3) + result.Y);
    }

    // ----- The sharper picture -----

    [Fact]
    public void SharpPicture_IsNeededOnThePhoneFromAbout1Point3_AndOnAComputerFromAbout2Point6()
    {
        // A portrait photo: its preview is 1440 px wide. Phone: 390 css px wide, 2.8 device pixels per css pixel. Computer: 555 css px wide.
        Assert.False(Call("sharpNeeded", 1.3, 390.0, 2.8, 1440.0).AsBoolean());
        Assert.True(Call("sharpNeeded", 1.35, 390.0, 2.8, 1440.0).AsBoolean());
        Assert.False(Call("sharpNeeded", 2.5, 555.0, 1.0, 1440.0).AsBoolean());
        Assert.True(Call("sharpNeeded", 2.6, 555.0, 1.0, 1440.0).AsBoolean());
    }

    [Fact]
    public void SharpPicture_IsNotNeededAtNormalSize()
    {
        Assert.False(Call("sharpNeeded", 1.0, 390.0, 2.8, 1440.0).AsBoolean());
    }

    // ----- The agreed numbers -----

    [Fact]
    public void TheLimits_AreTheAgreedNumbers()
    {
        Assert.Equal(1, Number("MIN_ZOOM"));
        Assert.Equal(4, Number("MAX_ZOOM"));
        Assert.Equal(2, Number("DOUBLE_TAP_MIN_ZOOM"));
    }
}
