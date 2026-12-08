using Jint;
using Jint.Native;
using PhotoLibrary.UI.Tests.Styles;

namespace PhotoLibrary.UI.Tests.Viewer;

/// <summary>
/// Task 3.3f-1: the rules of a tap and a double tap, in <c>viewer-zoom.js</c>. They are plain functions, so Jint (a JavaScript
/// engine for .NET) runs the real file here, with no browser. (Which events start and end a tap is in viewer.js, and is tried on a
/// computer and on the phone by checks 2.5 and 3.3.)
/// </summary>
public sealed class TapRulesTests
{
    private readonly Engine _engine = new();
    private readonly JsValue _rules;

    public TapRulesTests()
    {
        _engine.Modules.Add("rules", RepoFiles.Read("src", "PhotoLibrary.UI", "wwwroot", "js", "viewer-zoom.js"));
        _rules = _engine.Modules.Import("rules");
    }

    private bool IsTap(double movedPx, double heldMs) =>
        _rules.AsObject().Get("isTap").Call(movedPx, heldMs).AsBoolean();

    // first = where and when the first tap ended, second = where and when the next one went down
    private bool IsDoubleTap((double X, double Y, double T) first, (double X, double Y, double T) second) =>
        _rules.AsObject().Get("isDoubleTap").Call(Point(first), Point(second)).AsBoolean();

    private JsValue Point((double X, double Y, double T) point) =>
        JsValue.FromObject(_engine, new { x = point.X, y = point.Y, t = point.T });

    private double Number(string name) => _rules.AsObject().Get(name).AsNumber();

    [Fact]
    public void ALittleTouch_ThatEndsQuickly_IsATap()
    {
        Assert.True(IsTap(movedPx: 0, heldMs: 80));
        Assert.True(IsTap(movedPx: 9, heldMs: 499));
    }

    [Fact]
    public void AMoveOfTenPixelsOrMore_IsNotATap()
    {
        Assert.False(IsTap(movedPx: 10, heldMs: 80));
        Assert.False(IsTap(movedPx: 60, heldMs: 80));
    }

    [Fact]
    public void ALongPress_IsNotATap()
    {
        Assert.False(IsTap(movedPx: 0, heldMs: 500));
        Assert.False(IsTap(movedPx: 0, heldMs: 2000));
    }

    [Fact]
    public void TwoTaps_CloseInTimeAndPlace_AreADoubleTap()
    {
        Assert.True(IsDoubleTap((200, 300, 1000), (210, 305, 1180)));
        Assert.True(IsDoubleTap((200, 300, 1000), (200, 300, 1300))); // exactly 300 ms is still in time
    }

    [Fact]
    public void TwoTaps_TooFarApart_AreTwoSingleTaps()
    {
        Assert.False(IsDoubleTap((200, 300, 1000), (300, 300, 1100))); // 100 px away
        Assert.False(IsDoubleTap((200, 300, 1000), (249, 300, 1100))); // 49 px away: just too far
    }

    [Fact]
    public void TwoTaps_TooSlow_AreTwoSingleTaps()
    {
        Assert.False(IsDoubleTap((200, 300, 1000), (200, 300, 1301)));
        Assert.False(IsDoubleTap((200, 300, 1000), (200, 300, 2500)));
    }

    [Fact]
    public void TheNumbers_AreTheAgreedOnes()
    {
        Assert.Equal(300, Number("DOUBLE_TAP_MS")); // Android's own double-tap time
        Assert.Equal(48, Number("DOUBLE_TAP_PX"));
        Assert.Equal(10, Number("TAP_MAX_MOVE_PX"));
        Assert.Equal(500, Number("TAP_MAX_MS"));
    }
}
