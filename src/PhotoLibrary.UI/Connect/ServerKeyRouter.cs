using System.Collections.Concurrent;

namespace PhotoLibrary.UI.Connect;

/// <summary>The key that a server showed when the app only looked at it (<see cref="ServerKeyRouter.ReadKeyInto"/>).</summary>
public sealed class ShownKey
{
    public byte[]? Value { get; set; }
}

/// <summary>
/// The last handler of the app, right in front of the network (task 5.4c). It decides per request who checks the server:
/// <list type="bullet">
/// <item>the request names a key (<see cref="UsePin"/>): a handler that accepts only this key. A wrong key ends the connection before the request is
/// sent (<see cref="WrongServerKeyException"/>);</item>
/// <item>the request only wants to see the key (<see cref="ReadKeyInto"/>): the key is written down and the connection ALWAYS ends there, so nothing
/// is ever sent to a server whose key was not checked;</item>
/// <item>anything else: the plain handler. For https that is the system's own certificate check, as before.</item>
/// </list>
/// An open connection is not checked again. So one handler belongs to one key for its whole life, and another key gets another handler with its own
/// connections (rule 2 of the plan, section 12).
/// </summary>
/// <param name="plain">Sends without a key check of ours.</param>
/// <param name="createPinned">
/// Makes a handler that asks the given function about the key of the server's own certificate (the FIRST one of the list) and ends the connection
/// when the answer is false. Its error must hold <see cref="ServerKeyPin.WrongKeyText"/>.
/// </param>
public sealed class ServerKeyRouter(HttpMessageHandler plain, Func<Func<byte[]?, bool>, HttpMessageHandler> createPinned) : HttpMessageHandler
{
    private static readonly HttpRequestOptionsKey<string> PinOption = new("PhotoLibrary.ServerKey");
    private static readonly HttpRequestOptionsKey<ShownKey> ShowOption = new("PhotoLibrary.ShowServerKey");

    private readonly HttpMessageInvoker _plain = new(plain);
    private readonly ConcurrentDictionary<string, Lazy<HttpMessageInvoker>> _pinned = new();

    /// <summary>The request may only go to a server with this key. Null: no key check of ours (takes an older one away).</summary>
    public static void UsePin(HttpRequestMessage request, string? key)
    {
        if (key is null)
        {
            ((IDictionary<string, object?>)request.Options).Remove(PinOption.Key);
        }
        else
        {
            request.Options.Set(PinOption, key);
        }
    }

    public static string? PinOf(HttpRequestMessage request) => request.Options.TryGetValue(PinOption, out var key) ? key : null;

    /// <summary>Only look at the server's key: the request itself is never sent.</summary>
    public static void ReadKeyInto(HttpRequestMessage request, ShownKey shown) => request.Options.Set(ShowOption, shown);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var show = request.Options.TryGetValue(ShowOption, out var shown);
        var pin = PinOf(request);
        if (!show && pin is null)
        {
            return await _plain.SendAsync(request, cancellationToken);
        }

        if (request.RequestUri?.Scheme != Uri.UriSchemeHttps)
        {
            throw new HttpRequestException("A request to an encrypted server needs an https address."); // never sent
        }

        if (show)
        {
            using var reader = new HttpMessageInvoker(createPinned(key =>
            {
                shown!.Value = key;
                return false;
            }));
            return await SendCheckedAsync(reader, request, cancellationToken);
        }

        var invoker = _pinned.GetOrAdd(pin!, key => new Lazy<HttpMessageInvoker>(() => new HttpMessageInvoker(createPinned(shownKey => ServerKeyPin.IsSame(key, shownKey)))));
        return await SendCheckedAsync(invoker.Value, request, cancellationToken);
    }

    private static async Task<HttpResponseMessage> SendCheckedAsync(HttpMessageInvoker invoker, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await invoker.SendAsync(request, cancellationToken);
        }
        catch (Exception exception) when (exception is not (WrongServerKeyException or OperationCanceledException) && IsWrongKey(exception))
        {
            throw new WrongServerKeyException(exception);
        }
    }

    private static bool IsWrongKey(Exception exception)
    {
        for (var inner = exception; inner is not null; inner = inner.InnerException)
        {
            if (inner.Message.Contains(ServerKeyPin.WrongKeyText, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _plain.Dispose();
            foreach (var invoker in _pinned.Values.Where(invoker => invoker.IsValueCreated))
            {
                invoker.Value.Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
