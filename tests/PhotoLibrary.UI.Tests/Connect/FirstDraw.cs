using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>
/// Draws a component with Blazor's own <see cref="HtmlRenderer"/> and gives the HTML of its FIRST draw: what the person sees the moment the
/// tab opens, before any answer of the server came back (T20). The JS side is not run (no OnAfterRender here), which is fine: a tab must
/// be drawn before any of that.
/// </summary>
internal static class FirstDraw
{
    /// <param name="services">The services the component asks for (by type).</param>
    public static async Task<string> HtmlAsync<TComponent>(params object[] services)
        where TComponent : IComponent
    {
        var provider = new TestServices(services);
        await using var renderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(() =>
            renderer.BeginRenderingComponent<TComponent>(ParameterView.Empty).ToHtmlString());
    }

    /// <summary>
    /// Draws a component and lets the test use it like the page does (<paramref name="use"/> runs where the page's own events run). After that the page is
    /// left: the component is thrown away. No JS, so OnAfterRender does not run.
    /// </summary>
    public static async Task UseAsync<TComponent>(Dictionary<string, object?> parameters, Func<TComponent, Task> use, params object[] services)
        where TComponent : IComponent
    {
        var activator = new RememberingActivator();
        await using var renderer = new HtmlRenderer(new TestServices([.. services, activator]), NullLoggerFactory.Instance);
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(parameters));
            await use(activator.Made.OfType<TComponent>().Single());
        });
    }

    private sealed class RememberingActivator : IComponentActivator
    {
        public List<IComponent> Made { get; } = [];

        public IComponent CreateInstance(Type componentType)
        {
            var component = (IComponent)Activator.CreateInstance(componentType)!;
            Made.Add(component);
            return component;
        }
    }

    /// <summary>A very small service list: each object answers for its own type and the types it comes from.</summary>
    private sealed class TestServices(object[] services) : IServiceProvider
    {
        private readonly object[] _all = [.. services, new TestNavigation(), new NoJs(), TimeProvider.System];

        public object? GetService(Type serviceType) =>
            serviceType == typeof(IServiceProvider) ? this : _all.FirstOrDefault(serviceType.IsInstanceOfType);
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("https://0.0.0.1/", "https://0.0.0.1/");

        protected override void NavigateToCore(string uri, NavigationOptions options) => Uri = ToAbsoluteUri(uri).ToString();

        protected override void SetNavigationLockState(bool value)
        {
            // The viewer's history guard locks navigation; there is no browser here to tell.
        }
    }

    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            throw new InvalidOperationException("No JS in the first draw.");

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new InvalidOperationException("No JS in the first draw.");
    }
}

/// <summary>A "network" that never answers (a server that went quiet), until the request is cancelled. Counts the requests.</summary>
internal sealed class SilentNetwork : HttpMessageHandler
{
    public int Requests;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Requests);
        await Task.Delay(Timeout.Infinite, cancellationToken);
        throw new OperationCanceledException(cancellationToken);
    }
}

/// <summary>Holds every request until the test lets them go (<see cref="Release"/>), then passes them on.</summary>
internal sealed class HoldingHandler : DelegatingHandler
{
    private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release() => _gate.TrySetResult();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await _gate.Task.WaitAsync(cancellationToken);
        return await base.SendAsync(request, cancellationToken);
    }
}
