using Jint;
using PhotoLibrary.UI.Tests.Styles;

namespace PhotoLibrary.UI.Tests.Timeline;

/// <summary>
/// Task 5.1e: what a click or a key on a photo means, in <c>selection.js</c>. Jint runs the real file, with no browser. (The marks on the cells are looked at
/// in a real browser by check 5.1.)
/// </summary>
public sealed class SelectionScriptTests
{
    private readonly Engine _engine = new();

    public SelectionScriptTests()
    {
        _engine.Modules.Add("selection", RepoFiles.Read("src", "PhotoLibrary.UI", "wwwroot", "js", "selection.js"));
        _engine.Modules.Add("main", "import * as s from 'selection'; globalThis.s = s;");
        _engine.Modules.Import("main");
    }

    [Theory]
    [InlineData("offered:true, on:false, checkbox:false, shift:false", "open")]   // a normal click opens the photo, as always
    [InlineData("offered:true, on:false, checkbox:true, shift:false", "select")]
    [InlineData("offered:true, on:true, checkbox:false, shift:false", "select")]
    [InlineData("offered:true, on:true, checkbox:false, shift:true", "range")]
    [InlineData("offered:false, on:false, checkbox:true, shift:true", "open")]    // the server cannot do it (or the phone app): nothing changed
    public void Click_OpensOrSelects(string situation, string expected) =>
        Assert.Equal(expected, _engine.Evaluate($"s.clickAction({{{situation}}})").AsString());

    [Theory]
    [InlineData("offered:true, on:false, key:'Enter', shift:false, repeat:false", "open")]
    [InlineData("offered:true, on:true, key:'Enter', shift:false, repeat:false", "select")]
    [InlineData("offered:true, on:false, key:' ', shift:false, repeat:false", "select")]
    [InlineData("offered:true, on:true, key:' ', shift:true, repeat:false", "range")]
    [InlineData("offered:true, on:true, key:' ', shift:false, repeat:true", null)] // Space held down does not switch on and off
    [InlineData("offered:false, on:false, key:' ', shift:false, repeat:false", "open")]
    public void Key_OpensOrSelects(string situation, string? expected)
    {
        var answer = _engine.Evaluate($"s.keyAction({{{situation}}})");
        Assert.Equal(expected, answer.IsNull() ? null : answer.AsString());
    }

    /// <summary>Gate 5.1h: with aria-pressed Android's WebView gives TalkBack no name for the photo; a checkbox keeps it.</summary>
    [Fact]
    public void InSelectionMode_APhotoIsACheckboxForScreenReaders_AndAButtonAgainAfterwards()
    {
        _engine.Execute("""
            const cell = id => {
                const attributes = new Map([['data-asset', id], ['role', 'button']]);
                const classes = new Set();
                return {
                    getAttribute: name => attributes.get(name) ?? null,
                    setAttribute: (name, value) => attributes.set(name, value),
                    removeAttribute: name => attributes.delete(name),
                    classList: { contains: c => classes.has(c), toggle: (c, on) => on ? classes.add(c) : classes.delete(c) },
                    text: () => [attributes.get('role'), attributes.get('aria-checked') ?? '-', attributes.has('aria-pressed'), classes.has('selected')].join(' '),
                };
            };
            const cells = [cell('1'), cell('2')];
            const painter = s.createPainter({ querySelectorAll: () => cells, querySelector: q => cells.find(c => q.includes(c.getAttribute('data-asset'))), toggleAttribute() {} });
            const look = () => cells.map(c => c.text()).join(', ');
            """);

        string After(string change) => _engine.Evaluate($"painter.apply({{{change}}}), look()").AsString();

        Assert.Equal("checkbox true false true, checkbox false false false", After("on:true, added:['1'], removed:[]"));
        Assert.Equal("checkbox false false false, checkbox true false true", After("on:true, added:['2'], removed:['1']"));
        Assert.Equal("button - false false, button - false false", After("on:false, added:[], removed:['2']"));
    }

    [Theory]
    [InlineData(5, 5, true, true)]
    [InlineData(43, 43, true, true)]
    [InlineData(44, 5, true, false)]
    [InlineData(5, 60, true, false)]
    [InlineData(5, 5, false, false)] // a finger does not see the checkbox before selection mode: it opens the photo
    public void Checkbox_IsTheCornerOfThePhoto_AndOnlyForAMouse(int x, int y, bool mouse, bool expected) =>
        Assert.Equal(expected, _engine.Evaluate($"s.isCheckbox({x}, {y}, {(mouse ? "true" : "false")})").AsBoolean());
}
