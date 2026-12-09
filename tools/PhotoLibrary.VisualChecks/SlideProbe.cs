using System.Globalization;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// Task 3.3e: how the checks look at the viewer's slides. A slide is the picture of one item (<c>.viewer-stage</c> with its
/// <c>data-asset</c>); the shown item is at left = 0, its neighbours one screen to the right or left. The scripts below run in the
/// page; the judging code is plain C# (tested without a browser or a phone).
/// </summary>
internal static class SlideProbe
{
    /// <summary>The left edge of the slide of this item in CSS pixels, or null when the page has no such slide.</summary>
    public static string LeftScript(Guid assetId) =>
        $"() => document.querySelector(\".viewer-stage[data-asset='{assetId:D}']\")?.getBoundingClientRect().left ?? null";

    /// <summary>
    /// Writes down the left edge of the slide of this item once per drawn frame, for this many milliseconds, then answers with the
    /// list. A slide that is not on the page counts as -99999. Start it BEFORE the finger lifts: the first values are the held position.
    /// </summary>
    public static string SampleScript(Guid assetId, int milliseconds) =>
        $$"""
        () => new Promise(done => {
            const lefts = [];
            const end = performance.now() + {{milliseconds.ToString(CultureInfo.InvariantCulture)}};
            const tick = () => {
                const slide = document.querySelector(".viewer-stage[data-asset='{{assetId:D}}']");
                lefts.push(slide ? slide.getBoundingClientRect().left : -99999);
                if (performance.now() < end) { requestAnimationFrame(tick); } else { done(lefts); }
            };
            requestAnimationFrame(tick);
        })
        """;

    /// <summary>
    /// The ids of the slides on the page (-1, 0, +1) and whether each one's big picture (the preview, or a video's poster) has loaded:
    /// "-1:id:true|0:id:true|1:id:false". A slide that has no picture to load (a video without poster, a photo without thumbnails) counts as loaded.
    /// </summary>
    public const string SlidesScript = """
        () => [...document.querySelectorAll('.viewer-stage')].map(slide => {
            const preview = slide.querySelector('.viewer-preview');
            const loaded = !preview || !preview.hasAttribute('src') || (preview.complete && preview.naturalWidth > 0);
            return slide.dataset.slot + ':' + slide.dataset.asset + ':' + loaded;
        }).join('|')
        """;

    /// <summary>The slides on the page, from <see cref="SlidesScript"/>: slot, item id, picture loaded.</summary>
    public static IReadOnlyList<(int Slot, string Id, bool Loaded)> ParseSlides(string text) =>
        [.. text.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(part =>
        {
            var pieces = part.Split(':');
            return (int.Parse(pieces[0], CultureInfo.InvariantCulture), pieces[1], pieces[2] == "true");
        })];

    /// <summary>How a moving slide behaved, from its left edge in every drawn frame.</summary>
    /// <param name="Start">The first value: where it was while the finger held it.</param>
    /// <param name="End">The last value.</param>
    /// <param name="Between">How many different values lie strictly between the start and the rest place (left = 0): the frames of the animation.</param>
    /// <param name="OnlyTowardsRest">True when the slide never moved away from the rest place (no jump back, no overshoot past it).</param>
    public sealed record Motion(double Start, double End, int Between, bool OnlyTowardsRest)
    {
        /// <summary>
        /// A smooth slide or spring-back: it began away from the rest place, ended on it, only ever came closer, and was drawn in at
        /// least <paramref name="minimumFrames"/> steps between (so it was not a jump).
        /// </summary>
        public bool IsAnimatedToRest(int minimumFrames = 3) =>
            Math.Abs(Start) > 1 && EndsAtRest() && Between >= minimumFrames;

        /// <summary>
        /// The BEHAVIOUR only (task 3.Re): the slide ended on its rest place and never moved away from it (no jump back, no overshoot). How
        /// many frames were drawn on the way is a speed question, see <see cref="FramesEnough"/>. Nothing read at all is not "at rest".
        /// </summary>
        public bool EndsAtRest() => Math.Abs(End) <= 1 && OnlyTowardsRest;

        /// <summary>The speed part: it began away from the rest place and was drawn in at least <paramref name="minimumFrames"/> steps (not a jump). Judged on real phones only.</summary>
        public bool FramesEnough(int minimumFrames = 3) => Math.Abs(Start) > 1 && Between >= minimumFrames;
    }

    /// <summary>Reads the frames of a slide that moves to its rest place (left = 0).</summary>
    public static Motion Analyse(IReadOnlyList<double> lefts)
    {
        // Frames in which the slide was not on the page are left out.
        var values = lefts.Where(left => left > -90000).ToList();
        if (values.Count == 0)
        {
            return new Motion(0, 0, 0, false);
        }

        const double tolerance = 0.75; // a fraction of a pixel is rounding
        var towardsRest = true;
        for (var i = 1; i < values.Count; i++)
        {
            if (Math.Abs(values[i]) > Math.Abs(values[i - 1]) + tolerance)
            {
                towardsRest = false;
            }
        }

        var start = values[0];
        var between = values
            .Where(value => Math.Abs(value) > tolerance && Math.Abs(value) < Math.Abs(start) - tolerance)
            .Select(value => Math.Round(value))
            .Distinct()
            .Count();
        return new Motion(start, values[^1], between, towardsRest);
    }

    /// <summary>True when the slide stayed at the rest place in every frame (it did not follow a finger).</summary>
    public static bool NeverMoved(IReadOnlyList<double> lefts) =>
        lefts.Where(left => left > -90000).All(left => Math.Abs(left) <= 1);
}
