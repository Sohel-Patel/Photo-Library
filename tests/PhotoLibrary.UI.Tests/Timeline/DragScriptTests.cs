using System.Globalization;
using System.Text.RegularExpressions;
using Jint;
using PhotoLibrary.UI.Tests.Styles;

namespace PhotoLibrary.UI.Tests.Timeline;

/// <summary>
/// Task 5.1g: the numbers of the long press and of the scrolling at the edges, in <c>dragselect.js</c>. Jint runs the real file, with no browser. (A real finger is
/// tried on a phone by check 5.1 Part B.) In these tests the bars end at 100 and 700 px, so the zones are 100 to 164 and 636 to 700.
/// </summary>
public sealed class DragScriptTests
{
    private readonly Engine _engine = new();

    public DragScriptTests()
    {
        _engine.Modules.Add("dragselect", RepoFiles.Read("src", "PhotoLibrary.UI", "wwwroot", "js", "dragselect.js"));
        _engine.Modules.Add("main", "import * as d from 'dragselect'; globalThis.d = d;");
        _engine.Modules.Import("main");
    }

    private double Number(string script) => _engine.Evaluate(script).AsNumber();

    private double Speed(double y) => Number(string.Create(CultureInfo.InvariantCulture, $"d.edgeSpeed({y}, 100, 700)"));

    [Fact]
    public void EdgeZone_SpeedGrowsTowardsTheEdge()
    {
        double[] down = [Speed(640), Speed(660), Speed(680), Speed(700)];
        Assert.Equal(down.Order(), down);
        Assert.True(down[0] > 0 && down[3] > 5 * down[0]);
        Assert.Equal(1800, down[3]);
        Assert.Equal(1800, Speed(780)); // the finger is on the bar: not faster than at its edge
        Assert.Equal(-Speed(680), Speed(120)); // up is the same, the other way round
    }

    [Theory]
    [InlineData(164)]
    [InlineData(400)]
    [InlineData(636)]
    public void InTheMiddle_ThePageDoesNotScroll(double y) => Assert.Equal(0, Speed(y));

    [Fact]
    public void LowScreen_StillHasAMiddle()
    {
        // A phone on its side: 120 px between the bars. The zones are 40 px each.
        Assert.Equal(0, Number("d.edgeSpeed(150, 100, 220)"));
        Assert.True(Number("d.edgeSpeed(130, 100, 220)") < 0);
        Assert.True(Number("d.edgeSpeed(190, 100, 220)") > 0);
    }

    [Theory]
    [InlineData(20, 690, "[{top:705, bottom:2000}]", 5)]     // down: only until the unloaded part reaches the edge
    [InlineData(20, 690, "[{top:700, bottom:2000}]", 0)]     // it is there: wait
    [InlineData(20, 690, "[{top:650, bottom:2000}]", 0)]     // the finger is on it: wait
    [InlineData(20, 690, "[{top:0, bottom:300}]", 20)]       // an unloaded part above the finger does not stop the way down
    [InlineData(20, 690, "[{top:900, bottom:2000}]", 20)]    // still far away
    [InlineData(-20, 110, "[{top:-900, bottom:92}]", -8)]    // up: the same
    [InlineData(-20, 110, "[{top:-900, bottom:100}]", 0)]
    [InlineData(-20, 110, "[{top:500, bottom:900}]", -20)]
    [InlineData(-20, 110, "[]", -20)]
    public void UnloadedPart_StopsTheScrolling(double step, double y, string gaps, double expected) =>
        Assert.Equal(expected, Number($"d.allowedStep({step}, {y}, 100, 700, {gaps}) + 0"));

    [Theory]
    [InlineData(50, 50, 0)]
    [InlineData(101, 50, 0)]  // in the gap, nearer to the left one
    [InlineData(103, 50, 1)]
    [InlineData(150, 300, 1)] // far below: the nearest one still counts
    public void InAGap_TheNearestPhotoCounts(double x, double y, int expected) =>
        Assert.Equal(expected, Number($"d.nearest([{{left:0,top:0,right:100,bottom:100}},{{left:104,top:0,right:204,bottom:100}}], {x}, {y})"));

    [Theory]
    [InlineData(0, 9, false)]
    [InlineData(0, 10, true)]
    [InlineData(-8, 8, true)]
    public void AFingerThatMoves10Px_ScrollsInsteadOfSelecting(double dx, double dy, bool expected) =>
        Assert.Equal(expected, _engine.Evaluate($"d.movedTooFar({dx}, {dy})").AsBoolean());

    [Fact]
    public void LongPress_TakesHalfASecond_LikeTheVibrationOfThePhone() => Assert.Equal(500, Number("d.LONG_PRESS_MS"));

    [Fact]
    public void ListenerThatStopsScrolling_IsOnlyAddedAtTheLongPress()
    {
        // Trial 5.1a: a listener that may stop the scrolling and is always there makes normal flings start late.
        var script = RepoFiles.Read("src", "PhotoLibrary.UI", "wwwroot", "js", "dragselect.js");
        Assert.Single(Regex.Matches(script, @"'touchmove', \w+, \{ passive: false \}"));
        var longPress = script[script.IndexOf("function onLongPress()", StringComparison.Ordinal)..script.IndexOf("const onStart", StringComparison.Ordinal)];
        Assert.Contains("'touchmove', onMove, { passive: false }", longPress);
        Assert.DoesNotContain("vibrate(", script); // the WebView vibrates by itself: a second one would be felt twice
    }

    [Fact]
    public void PicturesInTheGrid_CannotBeDragged()
    {
        // Without draggable="false" the browser starts to drag the picture at the long press and takes the finger away (trial 5.1a).
        var month = RepoFiles.Read("src", "PhotoLibrary.UI", "Components", "Timeline", "MonthSection.razor");
        var pictures = Regex.Matches(month, "<img [^>]*>");
        Assert.NotEmpty(pictures);
        Assert.All(pictures, picture => Assert.Contains("draggable=\"false\"", picture.Value));
    }
}
