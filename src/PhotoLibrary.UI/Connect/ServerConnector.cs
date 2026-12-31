using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.UI.Connect;

/// <summary>What went wrong when connecting (or <see cref="None"/>).</summary>
public enum ConnectProblem
{
    None,
    NotAnAddress,
    PlainHttpOnInternet,
    CannotReach,
    NotPhotoLibrary,
    NotSetUp,
    ServerTooOld,
    CertificateNotTrusted,

    /// <summary>The server showed another key than the saved one (task 5.4c). Nothing was sent to it.</summary>
    WrongKey,

    /// <summary>The phone used this server encrypted before, and it does not answer that way now.</summary>
    NotEncryptedAnyMore,

    /// <summary>No encrypted connection is possible, and the app does not begin with a plain one (from version 0.6).</summary>
    NoEncryption,
}

/// <summary>The result of looking at an address: the server's answer, or the problem with a message for the person.</summary>
/// <param name="Key">The key (base64) that the server at <paramref name="Address"/> proved to have, for an encrypted connection of ours. Else null.</param>
/// <param name="KeyIsNew">True when the phone saw this key now for the first time, so nobody checked it.</param>
/// <param name="KeyWasChecked">The key is the one of a QR code from the server's own screen (task 5.4e).</param>
/// <param name="ReplacesKey">This phone knows another key for this server. Only together with <paramref name="KeyWasChecked"/>.</param>
public sealed record ConnectResult(
    ConnectProblem Problem, string? Message, Uri? Address, ServerInfoResponse? Info, string? Key = null, bool KeyIsNew = false,
    bool KeyWasChecked = false, bool ReplacesKey = false)
{
    public bool Succeeded => Problem == ConnectProblem.None;

    /// <summary>The server to remember. Only for a result that <see cref="Succeeded"/>.</summary>
    public SavedServer ToSavedServer() =>
        Succeeded
            ? new SavedServer(Address!, Info!.ServerId!.Value, Info.ServerName, Key, Encrypted: Key is not null, KeyFromFirstContact: KeyIsNew)
            : throw new InvalidOperationException("The connection did not work.");
}

/// <summary>The messages of the "Connect to your server" screen, in simple words.</summary>
public static class ConnectTexts
{
    public static string CannotReach(Uri address) =>
        $"Cannot reach {address.Authority}. Check that the server is running, that this phone is on the same Wi-Fi, and the address.";

    public static string NotPhotoLibrary(Uri address) => $"{address.Authority} answered, but it is not a PhotoLibrary server.";

    public const string NotSetUp = "This server is not set up yet. Finish the setup on the computer first.";

    public const string ServerTooOld = "This server is too old for the app. Update the server on the computer.";

    public const string CertificateNotTrusted = "The server's certificate is not trusted by this phone.";

    /// <summary>The server at the address has another key than the one this phone saved.</summary>
    public const string WrongKey =
        "This server has another security key than the one this phone knows. Nothing was sent to it. " +
        "If the server was reinstalled or moved, scan a new QR code from the server's web page.";

    /// <summary>The phone used an encrypted connection with this server before. There is no "connect anyway".</summary>
    public const string NotEncryptedAnyMore = "This server used an encrypted connection before. It does not answer with one now.";

    /// <summary>The server says it accepts only encrypted connections, but cannot make one now.</summary>
    public const string ServerCannotEncrypt =
        "This server cannot make an encrypted connection now. Open PhotoLibrary in the web browser on the server PC to see why.";

    /// <summary>A server from before the encrypted connection.</summary>
    public const string ServerHasNoEncryption =
        "This server is too old: it has no encrypted connection. Update PhotoLibrary on the server PC, then try again.";

    /// <summary>At start, another server answers at the saved address.</summary>
    public static string NotTheServerYouLoggedInTo(Uri address) =>
        $"The server at {address.Authority} is not the one you logged in to. Connect again to choose a server.";
}

/// <summary>
/// Looks at an address: asks <c>server/info</c> (no login needed) with a short time limit and says whether this is a
/// PhotoLibrary server that is ready for use. It saves nothing and sends no token.
/// </summary>
public sealed class ServerConnector
{
    /// <summary>How long the server may take to answer before "cannot reach".</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>An answer bigger than this is not from a PhotoLibrary server (its info is a few hundred bytes).</summary>
    private const int MaxAnswerBytes = 64 * 1024;

    private readonly HttpClient _http;
    private readonly HomeNetwork _home;
    private readonly Func<Uri, bool>? _mayStayPlain;
    private readonly TimeProvider _time;
    private readonly ServerConnection? _connection;

    /// <param name="network">The handler that really sends (in tests: the pretend server).</param>
    /// <param name="connection">
    /// Knows which servers this phone used encrypted before. Without it (some tests) this class knows of none; <see cref="ServerConnection"/> then still
    /// refuses to save a plain address for them.
    /// </param>
    /// <param name="mayStayPlain">
    /// Which addresses may be used without encryption. None given (the release app): no address. The Debug app says "this phone itself"
    /// (127.0.0.1), where the phone checks put their small plain servers with <c>adb reverse</c>: that never leaves the cable.
    /// </param>
    public ServerConnector(
        HttpMessageHandler network, HomeNetwork home, TimeProvider time, ServerConnection? connection = null, Func<Uri, bool>? mayStayPlain = null)
    {
        _mayStayPlain = mayStayPlain;
        _home = home;
        _connection = connection;
        _http = new HttpClient(new HomeNetworkOnlyHandler(home) { InnerHandler = network }, disposeHandler: false)
        {
            // Our own limit is below (MaxAnswerBytes): this client has no answer bigger than the headers to wait for.
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
        _time = time;
    }

    /// <summary>May the app talk to this address without encryption? See the constructor.</summary>
    public bool MayStayPlain(Uri address) => _mayStayPlain?.Invoke(address) == true;

    /// <summary>
    /// Reads what the person typed and asks the server there. When the server also has an encrypted port, the result is the encrypted address
    /// (<see cref="EncryptAsync"/>), so the login already goes over it.
    /// </summary>
    public async Task<ConnectResult> ConnectAsync(string? typed, CancellationToken cancellationToken)
    {
        var parsed = ServerAddress.Parse(typed);
        if (!parsed.IsValid)
        {
            return Failed(ConnectProblem.NotAnAddress, parsed.Error!, null);
        }

        var found = await ProbeAsync(parsed.Address!, cancellationToken);

        // https typed, and the certificate is one that Android does not know: at home that is our own server, which makes its certificate by itself.
        // (Android does not always say why a handshake failed, so "cannot reach" is looked at too.)
        return found.Problem is ConnectProblem.CertificateNotTrusted or ConnectProblem.CannotReach
            && parsed.Address!.Scheme == Uri.UriSchemeHttps
            && await _home.IsAtHomeAsync(parsed.Address, cancellationToken)
            ? await FirstContactAsync(parsed.Address, found, cancellationToken)
            : await EncryptAsync(found, cancellationToken);
    }

    /// <summary>
    /// From a plain answer to the encrypted port of the same computer (task 5.4c). Everything after <c>server/info</c> (a login, a code) then goes there.
    /// <list type="bullet">
    /// <item>The phone used this server encrypted before: only the encrypted port with the same key will do. Otherwise the result is a problem,
    /// never the plain address.</item>
    /// <item>The phone knows the key from its login (task 4.9d): the encrypted port must show this key.</item>
    /// <item>The phone knows no key: it saves the one it sees (question H8). It says so in Settings.</item>
    /// <item>The encrypted port does not answer (an old server, a firewall): a problem. The app does not log in or send a code without
    /// encryption (<see cref="MayStayPlain"/> is the exception for the checks).</item>
    /// </list>
    /// </summary>
    public async Task<ConnectResult> EncryptAsync(ConnectResult found, CancellationToken cancellationToken)
    {
        if (!found.Succeeded || found.Key is not null)
        {
            return found;
        }

        var id = found.Info!.ServerId!.Value;
        var mark = await ReadMarkAsync(id, cancellationToken);
        if (found.Address!.Scheme == Uri.UriSchemeHttps)
        {
            // Android itself trusts the certificate (an internet name). Good enough, unless the phone knows the server's own key.
            return mark is null ? found : await AtMarkedServerAsync(found.Address, id, mark, cancellationToken);
        }

        var https = EncryptedAddress(found.Address, found.Info.HttpsPort);
        if (mark is not null)
        {
            return https is null
                ? Failed(ConnectProblem.NotEncryptedAnyMore, ConnectTexts.NotEncryptedAnyMore, found.Address)
                : await AtMarkedServerAsync(https, id, mark, cancellationToken);
        }

        if (https is null)
        {
            return Plain(found, found.Info.HttpsOnly ? ConnectTexts.ServerCannotEncrypt : ConnectTexts.ServerHasNoEncryption);
        }

        var known = KnownKeyOf(id);
        var key = known ?? await ReadKeyAsync(https, cancellationToken);
        if (key is null)
        {
            return Plain(found, PairingTexts.NoEncryptedAnswer(https));
        }

        var encrypted = await ProbeAsync(https, cancellationToken, ServerTrust.QuestionTimeout, key);
        return encrypted switch
        {
            { Succeeded: true, Info.ServerId: { } shown } when shown == id => encrypted with { KeyIsNew = known is null },
            { Problem: ConnectProblem.WrongKey } => encrypted,
            _ => Plain(found, PairingTexts.NoEncryptedAnswer(https)),
        };
    }

    /// <summary>There is no encrypted way to this server: the plain answer counts only where a plain connection is allowed.</summary>
    private ConnectResult Plain(ConnectResult found, string problem) =>
        MayStayPlain(found.Address!) ? found : Failed(ConnectProblem.NoEncryption, problem, found.Address);

    /// <summary>The https address of the same computer, or null when the server named no usable port.</summary>
    public static Uri? EncryptedAddress(Uri plain, int? httpsPort) =>
        httpsPort is > 0 and <= 65535 and var port ? new UriBuilder(Uri.UriSchemeHttps, plain.Host, port).Uri : null;

    /// <summary>
    /// The key (base64) of the server at an https address, or null when nobody answers there with a key that a PhotoLibrary server can have. The
    /// connection always ends in the handshake: no request reaches the server.
    /// </summary>
    public async Task<string?> ReadKeyAsync(Uri address, CancellationToken cancellationToken)
    {
        using var timeLimit = new CancellationTokenSource(ServerTrust.QuestionTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeLimit.Token);
        var shown = new ShownKey();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(address, "api/v1/server/info"));
            ServerKeyRouter.ReadKeyInto(request, shown);
            using var _ = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            return null; // an answer without a refused handshake: not our way of looking at a key
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return shown.Value is { } key && ServerKeyPin.IsUsable(key) ? Convert.ToBase64String(key) : null;
        }
    }

    /// <summary>
    /// The server at an https address, only if it has the key of a QR code (task 5.4e). First the key is looked at (no request is sent), then only a
    /// server that has it gets <c>server/info</c>.
    /// </summary>
    public async Task<ConnectResult> FindByKeyAsync(Uri https, string fingerprint, CancellationToken cancellationToken)
    {
        if (await ReadKeyAsync(https, cancellationToken) is not { } key)
        {
            return Failed(ConnectProblem.CannotReach, PairingTexts.NoEncryptedAnswer(https), https);
        }

        if (ServerKeyInLink.Fingerprint(Convert.FromBase64String(key)) != fingerprint)
        {
            return Failed(ConnectProblem.WrongKey, PairingTexts.WrongKey, https);
        }

        var found = await ProbeAsync(https, cancellationToken, ServerTrust.QuestionTimeout, key);
        if (!found.Succeeded)
        {
            return found;
        }

        var id = found.Info!.ServerId!.Value;
        var known = await ReadMarkAsync(id, cancellationToken) ?? KnownKeyOf(id);
        return found with { KeyWasChecked = true, ReplacesKey = known is not null && known != key };
    }

    /// <summary>A typed https address of the home network, with a certificate that only our own server can have made.</summary>
    private async Task<ConnectResult> FirstContactAsync(Uri https, ConnectResult withoutOurCheck, CancellationToken cancellationToken)
    {
        if (await ReadKeyAsync(https, cancellationToken) is not { } key)
        {
            return withoutOurCheck;
        }

        var found = await ProbeAsync(https, cancellationToken, key: key);
        if (!found.Succeeded)
        {
            return found;
        }

        var id = found.Info!.ServerId!.Value;
        var known = await ReadMarkAsync(id, cancellationToken) ?? KnownKeyOf(id);
        return known is null || known == key
            ? found with { KeyIsNew = known is null }
            : Failed(ConnectProblem.WrongKey, ConnectTexts.WrongKey, https);
    }

    private async Task<ConnectResult> AtMarkedServerAsync(Uri https, Guid id, string mark, CancellationToken cancellationToken)
    {
        var found = await ProbeAsync(https, cancellationToken, key: mark);
        return found is { Succeeded: true, Info.ServerId: { } shown } && shown == id ? found
            : found.Problem == ConnectProblem.WrongKey ? found
            : Failed(ConnectProblem.NotEncryptedAnyMore, ConnectTexts.NotEncryptedAnyMore, https);
    }

    private async Task<string?> ReadMarkAsync(Guid id, CancellationToken cancellationToken) =>
        _connection is null ? null : await _connection.ReadMarkAsync(id, cancellationToken);

    private string? KnownKeyOf(Guid id) => _connection?.Current is { } current && current.ServerId == id ? current.PublicKey : null;

    /// <summary>
    /// Asks <c>server/info</c> at the address. <paramref name="limit"/> is how long the server may take; none given:
    /// <see cref="Timeout"/> (5 s, the Connect screen). The regular "is it on?" question of the app uses a shorter one.
    /// <paramref name="key"/>: only a server with this key gets the question (https only).
    /// </summary>
    public async Task<ConnectResult> ProbeAsync(Uri address, CancellationToken cancellationToken, TimeSpan? limit = null, string? key = null)
    {
        using var timeLimit = new CancellationTokenSource(limit ?? Timeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeLimit.Token);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(address, "api/v1/server/info"));
            ServerKeyRouter.UsePin(request, key);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token);

            // 503 = "the server is there, but not working right now" (task 4.2b: its library disk is missing, or it is another
            // library). For the phone that is "the server is off", NOT "this is another server": the saved login stays.
            if (response.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable)
            {
                await DrainAsync(response, linked.Token);
                return Failed(ConnectProblem.CannotReach, ConnectTexts.CannotReach(address), address);
            }

            if (!response.IsSuccessStatusCode)
            {
                await DrainAsync(response, linked.Token);
                return Judge(address, null);
            }

            var judged = Judge(address, await ReadInfoAsync(response, linked.Token));
            return judged.Succeeded ? judged with { Key = key } : judged;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failed(ConnectProblem.CannotReach, ConnectTexts.CannotReach(address), address); // the time limit
        }
        catch (PlainHttpNotAllowedException)
        {
            return Failed(ConnectProblem.PlainHttpOnInternet, HomeNetwork.PlainHttpMessage, address);
        }
        catch (WrongServerKeyException)
        {
            return Failed(ConnectProblem.WrongKey, ConnectTexts.WrongKey, address);
        }
        catch (HttpRequestException exception) when (IsCertificateProblem(exception))
        {
            return Failed(ConnectProblem.CertificateNotTrusted, ConnectTexts.CertificateNotTrusted, address);
        }
        catch (HttpRequestException)
        {
            return Failed(ConnectProblem.CannotReach, ConnectTexts.CannotReach(address), address);
        }
    }

    private static ConnectResult Judge(Uri address, ServerInfoResponse? info)
    {
        if (info is null || info.Name != ProductInfo.Name)
        {
            return Failed(ConnectProblem.NotPhotoLibrary, ConnectTexts.NotPhotoLibrary(address), address);
        }

        if (!info.StorageReady || !info.SetupDone)
        {
            return Failed(ConnectProblem.NotSetUp, ConnectTexts.NotSetUp, address);
        }

        if (info.ServerId is null)
        {
            return Failed(ConnectProblem.ServerTooOld, ConnectTexts.ServerTooOld, address);
        }

        return new ConnectResult(ConnectProblem.None, null, address, info);
    }

    /// <summary>
    /// Reads and throws away the body of an answer we do not use. The response is read with <c>ResponseHeadersRead</c>: disposing it
    /// with the body unread makes Android's HTTP stack finish the body by a BLOCKING read on the thread that disposes it, which is the
    /// app's main thread at start ("NetworkOnMainThreadException", found by check 3.4 step 9 with a 503 answer). Reading it here,
    /// asynchronously, avoids that. A body that is too big or breaks is simply dropped.
    /// </summary>
    private static async Task DrainAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            var chunk = new byte[8192];
            long total = 0;
            int read;
            while ((read = await body.ReadAsync(chunk, cancellationToken)) > 0 && (total += read) <= MaxAnswerBytes)
            {
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or ObjectDisposedException)
        {
            // Nothing is needed from this body.
        }
    }

    /// <summary>The answer as server info, or null when it is not one (not JSON, wrong shape, or far too big).</summary>
    private static async Task<ServerInfoResponse?> ReadInfoAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxAnswerBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        try
        {
            return JsonSerializer.Deserialize<ServerInfoResponse>(Encoding.UTF8.GetString(buffer.ToArray()), JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsCertificateProblem(Exception exception)
    {
        for (var inner = exception; inner is not null; inner = inner.InnerException)
        {
            if (inner is AuthenticationException)
            {
                return true;
            }
        }

        return false;
    }

    private static ConnectResult Failed(ConnectProblem problem, string message, Uri? address) => new(problem, message, address, null);
}
