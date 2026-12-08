using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Task 3.3e: the part of the viewer checks that judges a slide from its position in every drawn frame (no browser, no phone).</summary>
public sealed class SlideProbeTests
{
    [Fact]
    public void ASlideThatGlidesToTheRestPlace_IsASmoothSlide()
    {
        // Held 273 px to the right, then 8 frames of the animation, then at rest.
        double[] lefts = [273, 273, 273, 240, 190, 130, 80, 40, 15, 3, 0, 0];

        var motion = SlideProbe.Analyse(lefts);

        Assert.True(motion.IsAnimatedToRest());
        Assert.Equal(273, motion.Start);
        Assert.Equal(0, motion.End);
        Assert.Equal(7, motion.Between);
    }

    [Fact]
    public void ASlideThatJumpsToTheRestPlace_IsNotSmooth()
    {
        double[] lefts = [273, 273, 273, 0, 0, 0];

        Assert.False(SlideProbe.Analyse(lefts).IsAnimatedToRest());
    }

    [Fact]
    public void ASlideThatMovesAwayFromTheRestPlace_IsNotASlideToRest()
    {
        double[] lefts = [273, 200, 120, 160, 80, 0];

        Assert.False(SlideProbe.Analyse(lefts).IsAnimatedToRest());
    }

    [Fact]
    public void ASlideThatStopsBeforeTheRestPlace_IsNotFinished()
    {
        double[] lefts = [273, 273, 200, 120, 80, 60, 60];

        Assert.False(SlideProbe.Analyse(lefts).IsAnimatedToRest());
    }

    [Fact]
    public void ASlideToThePreviousItem_MovesTheOtherWay_AndIsJudgedTheSame()
    {
        double[] lefts = [-300, -300, -250, -150, -70, -20, 0];

        Assert.True(SlideProbe.Analyse(lefts).IsAnimatedToRest());
    }

    [Fact]
    public void FramesWithoutTheSlide_AreLeftOut()
    {
        double[] lefts = [-99999, 120, 80, 40, 10, 0];

        var motion = SlideProbe.Analyse(lefts);

        Assert.Equal(120, motion.Start);
        Assert.True(motion.IsAnimatedToRest());
    }

    [Fact]
    public void NoFramesAtAll_IsNotASlide()
    {
        Assert.False(SlideProbe.Analyse([]).IsAnimatedToRest());
        Assert.False(SlideProbe.Analyse([-99999, -99999]).IsAnimatedToRest());
    }

    [Fact]
    public void ASlideThatDidNotStartAwayFromTheRestPlace_IsNotAnAnimation()
    {
        double[] lefts = [0, 0, 0, 0];

        Assert.False(SlideProbe.Analyse(lefts).IsAnimatedToRest());
    }

    [Fact]
    public void ASlideThatStaysAtTheRestPlace_NeverMoved()
    {
        Assert.True(SlideProbe.NeverMoved([0, 0.4, 0, -0.5]));
        Assert.False(SlideProbe.NeverMoved([0, 0, 12, 0]));
    }

    [Fact]
    public void TheSlidesOfThePage_AreReadFromItsText()
    {
        var slides = SlideProbe.ParseSlides("-1:aaa:true|0:bbb:true|1:ccc:false");

        Assert.Equal([(-1, "aaa", true), (0, "bbb", true), (1, "ccc", false)], slides);
    }

    [Fact]
    public void APageWithNoSlides_GivesAnEmptyList()
    {
        Assert.Empty(SlideProbe.ParseSlides(""));
    }

    [Fact]
    public void TheLeftEdgeScript_NamesTheSlideOfThatItem()
    {
        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");

        Assert.Contains("11111111-2222-3333-4444-555555555555", SlideProbe.LeftScript(id));
        Assert.Contains("data-asset='11111111-2222-3333-4444-555555555555'", SlideProbe.SampleScript(id, 700));
        Assert.Contains("performance.now() + 700", SlideProbe.SampleScript(id, 700));
    }
}
