using Microsoft.Playwright;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// The measuring script of checks 3.R and 3.R-web, run for real in headless Chrome (like the checks do) on small made-up pages.
/// Gate 3.9c: on the setup wizard's step 3 the script crashed with "Cannot read properties of undefined (reading '0')": a checkbox is measured as
/// its label, and a label that holds its OWN text ("Set a limit") had already been measured as an item, whose id was then taken away.
/// </summary>
public sealed class PageProbeScriptTests : IAsyncLifetime
{
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public async Task InitializeAsync()
    {
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "chrome", Headless = true });
    }

    public async Task DisposeAsync()
    {
        if (_browser is not null)
        {
            await _browser.DisposeAsync();
        }

        _playwright?.Dispose();
    }

    private async Task<PageProbe> MeasureAsync(string body)
    {
        var page = await _browser!.NewPageAsync(new BrowserNewPageOptions { ViewportSize = new ViewportSize { Width = 390, Height = 844 } });
        await page.SetContentAsync($"<!DOCTYPE html><html><body style=\"margin:16px;font:16px sans-serif\">{body}</body></html>");
        return await PageProbeScript.MeasureAsync(page);
    }

    // The markup of the setup wizard's step 3 (LimitStep.razor): the text right in the label, next to the checkbox.
    private const string WizardLimitStep = """
        <p>You can stop PhotoLibrary from using the whole disk.</p>
        <label class="checkbox-label" for="setup-limit-enabled" style="display:flex;gap:8px;align-items:center;min-height:44px">
            <input id="setup-limit-enabled" type="checkbox" />
            Set a limit
        </label>
        <button type="button" style="min-height:44px">Next</button>
        """;

    [Theory]
    [InlineData("", new[] { "more" })]
    [InlineData("open", new[] { "more", "inside" })]
    public async Task WhatIsInsideAClosedSection_IsNotMeasured(string open, string[] seen)
    {
        var probe = await MeasureAsync($"""
            <details {open}>
                <summary data-testid="more" style="min-height:44px">More help</summary>
                <button type="button" data-testid="inside" style="min-height:44px">Open settings</button>
            </details>
            """);

        Assert.Equal(seen, probe.Boxes.Where(b => b.Name is "more" or "inside").Select(b => b.Name).Distinct());
    }

    [Fact]
    public async Task TheNumberInTheSelectionBar_IsMeasured_ButItsCopyForScreenReadersIsNot()
    {
        var probe = await MeasureAsync("""
            <div style="position:fixed;top:0">
                <span aria-hidden="true" data-testid="selection-count">12 selected</span>
                <span style="position:absolute;width:1px;height:1px;overflow:hidden;clip-path:inset(50%);white-space:nowrap">12 selected</span>
                <span aria-hidden="true">an icon</span>
            </div>
            """);

        var box = Assert.Single(probe.Boxes);
        Assert.Equal("selection-count", box.Name);
        Assert.False(box.Cut);
    }

    // A question whose message scrolls above its button, like the app's ConfirmDialog. The second name is half scrolled out.
    private static string Question(string names, string scroll = "overflow-y:auto") => $"""
        <dialog open style="width:200px;height:200px;padding:0;margin:0;overflow:hidden">
            <div data-testid="message" style="height:100px;{scroll}"><p style="margin:0;height:60px">Text</p>{names}</div>
            <button type="button" style="width:200px;height:60px">Turn on</button>
        </dialog>
        """;

    private const string TwoNames = "<p style=\"margin:0;height:30px\">Anna</p><p style=\"margin:0;height:30px\">Ben</p><p style=\"margin:0;height:200px\">Eva</p>";

    [Fact]
    public async Task ANameHalfScrolledOut_IsNoProblem()
    {
        var probe = await MeasureAsync(Question(TwoNames));

        Assert.Contains(probe.Boxes, box => box.Text == "Ben");
        Assert.Empty(LayoutRules.Overlaps(probe));
        Assert.Empty(LayoutRules.CutOff(probe));
    }

    [Fact]
    public async Task ANameUnderTheButton_IsStillAProblem_WhenTheMessageDoesNotScroll()
    {
        var probe = await MeasureAsync(Question(TwoNames, scroll: ""));

        Assert.NotEmpty(LayoutRules.Overlaps(probe));
    }

    [Fact]
    public async Task AWordTooWideForAScrollingMessage_IsStillCut()
    {
        var probe = await MeasureAsync(Question("<p style=\"margin:0;height:30px\">http://localhost:5080/a-very-long-address-without-spaces</p>"));

        Assert.NotEmpty(LayoutRules.CutOff(probe));
    }

    [Fact]
    public async Task CheckboxWhoseLabelHasItsOwnText_IsMeasured_WithoutTheScriptCrashing()
    {
        var probe = await MeasureAsync(WizardLimitStep);

        var label = Assert.Single(probe.Boxes, box => box.Kind == BoxKind.Text && box.Text == "Set a limit");
        var checkbox = Assert.Single(probe.Boxes, box => box.Kind == BoxKind.Field);
        Assert.Equal(label.Top, checkbox.Top, 1); // the checkbox is measured as its label's box ...
        Assert.Equal(label.Bottom, checkbox.Bottom, 1);
        Assert.Contains(label.Id, checkbox.Ancestors); // ... and lies INSIDE the label item, so it is not an overlap
        Assert.Contains(probe.Boxes, box => box.Kind == BoxKind.Button && box.Text == "Next");
    }

    [Fact]
    public async Task CheckboxWhoseLabelHasItsOwnText_GivesNoOverlapAndNothingCut()
    {
        var probe = await MeasureAsync(WizardLimitStep);

        Assert.Empty(LayoutRules.Overlaps(probe));
        Assert.Empty(LayoutRules.CutOff(probe));
        Assert.Empty(LayoutRules.OffScreen(probe));
    }

    [Fact]
    public async Task RadioWhoseTextIsInASpan_IsStillTheLabelsBox_AsBefore()
    {
        // The Backup tab's "Back up over" choices: the words are in a span inside the label, so the label itself is no item.
        var probe = await MeasureAsync("""
            <label style="display:flex;gap:8px;min-height:44px"><input type="radio" name="n" /><span>Wi-Fi only</span></label>
            <label style="display:flex;gap:8px;min-height:44px"><input type="radio" name="n" /><span>Wi-Fi and mobile data</span></label>
            """);

        var radios = probe.Boxes.Where(box => box.Kind == BoxKind.Field).ToList();
        Assert.Equal(2, radios.Count);
        foreach (var words in new[] { "Wi-Fi only", "Wi-Fi and mobile data" })
        {
            var text = Assert.Single(probe.Boxes, box => box.Kind == BoxKind.Text && box.Text == words);
            Assert.Contains(text.Ancestors, id => radios.Any(radio => radio.Id == id)); // the words are a child of the radio's box
        }

        Assert.Empty(LayoutRules.Overlaps(probe));
    }

    [Fact]
    public async Task ContentBottom_IsFound_ForEveryItem_AlsoWithACheckboxLabel()
    {
        var probe = await MeasureAsync(WizardLimitStep);

        Assert.Equal(probe.Boxes.Max(box => box.Bottom), probe.ContentBottom, 1);
    }
}
