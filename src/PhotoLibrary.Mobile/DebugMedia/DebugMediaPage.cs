#if DEBUG
using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace PhotoLibrary.Mobile.DebugMedia;

// DEBUG BUILDS ONLY: the whole file is inside one #if DEBUG (see DebugMediaHost). Opened only by check 3.8 (through
// Blazor.navigateTo("media-test")): it is not in the bottom bar and no other page links to it.

/// <summary>The Debug media page: one box for a test command and the answers as text with test ids (a plain C# component, so it can sit inside #if DEBUG).</summary>
[Route(DebugMediaPage.RouteText)]
public sealed class DebugMediaPage : ComponentBase, IDisposable
{
    public const string RouteText = "/media-test";

    private string _command = "";
    private Timer? _timer;

    [Inject]
    private DebugMediaHost Host { get; set; } = default!;

    protected override void OnInitialized()
    {
        Host.Changed += OnChanged;
        _timer = new Timer(_ => OnChanged(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    private void OnChanged() => _ = InvokeAsync(StateHasChanged);

    protected override void BuildRenderTree(RenderTreeBuilder b)
    {
        var seq = 0;
        b.OpenElement(seq++, "div");
        b.AddAttribute(seq++, "class", "engine-test");

        b.OpenElement(seq++, "h1");
        b.AddContent(seq++, "Media test (Debug)");
        b.CloseElement();

        b.OpenElement(seq++, "input");
        b.AddAttribute(seq++, "type", "text");
        b.AddAttribute(seq++, "data-testid", "media-command");
        b.AddAttribute(seq++, "value", _command);
        b.AddAttribute(seq++, "oninput", EventCallback.Factory.Create<ChangeEventArgs>(this, e => _command = e.Value?.ToString() ?? ""));
        b.CloseElement();

        b.OpenElement(seq++, "button");
        b.AddAttribute(seq++, "type", "button");
        b.AddAttribute(seq++, "data-testid", "media-do");
        b.AddAttribute(seq++, "onclick", EventCallback.Factory.Create(this, () => _ = Host.RunCommandAsync(_command)));
        b.AddContent(seq++, "Do");
        b.CloseElement();

        b.OpenElement(seq++, "p");
        b.AddAttribute(seq++, "data-testid", "media-command-result");
        b.AddAttribute(seq++, "data-text", Host.CommandResult);
        b.AddAttribute(seq++, "data-busy", Host.IsBusy ? "true" : "false");
        b.AddAttribute(seq++, "data-count", Host.CommandsDone.ToString(CultureInfo.InvariantCulture));
        b.AddContent(seq++, Host.CommandResult);
        b.CloseElement();

        b.OpenElement(seq++, "p");
        b.AddAttribute(seq++, "data-testid", "media-permissions");
        b.AddContent(seq++, Host.Permissions.ToString());
        b.CloseElement();

        b.OpenElement(seq++, "pre");
        b.AddAttribute(seq++, "data-testid", "media-log");
        b.AddContent(seq++, string.Join('\n', Host.LogLines.TakeLast(300)));
        b.CloseElement();

        b.CloseElement();
    }

    public void Dispose()
    {
        Host.Changed -= OnChanged;
        _timer?.Dispose();
    }
}
#endif
