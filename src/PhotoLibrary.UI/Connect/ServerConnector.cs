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
}

/// <summary>The result of looking at an address: the server's answer, or the problem with a message for the person.</summary>
public sealed record ConnectResult(ConnectProblem Problem, string? Message, Uri? Address, ServerInfoResponse? Info)
{
    public bool Succeeded => Problem == ConnectProblem.None;

    /// <summary>The server to remember. Only for a result that <see cref="Succeeded"/>.</summary>
    public SavedServer ToSavedServer() =>
        Succeeded ? new SavedServer(Address!, Info!.ServerId!.Value, Info.ServerName) : throw new InvalidOperationException("The connection did not work.");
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
    private readonly TimeProvider _time;

    /// <param name="network">The handler that really sends (in tests: the pretend server).</param>
    public ServerConnector(HttpMessageHandler network, HomeNetwork home, TimeProvider time)
    {
        _http = new HttpClient(new HomeNetworkOnlyHandler(home) { InnerHandler = network }, disposeHandler: false)
        {
            // Our own limit is below (MaxAnswerBytes): this client has no answer bigger than the headers to wait for.
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
        _time = time;
    }

    /// <summary>Reads what the person typed, then <see cref="ProbeAsync"/>.</summary>
    public async Task<ConnectResult> ConnectAsync(string? typed, CancellationToken cancellationToken)
    {
        var parsed = ServerAddress.Parse(typed);
        return parsed.IsValid
            ? await ProbeAsync(parsed.Address!, cancellationToken)
            : Failed(ConnectProblem.NotAnAddress, parsed.Error!, null);
    }

    /// <summary>
    /// Asks <c>server/info</c> at the address. <paramref name="limit"/> is how long the server may take; none given:
    /// <see cref="Timeout"/> (5 s, the Connect screen). The regular "is it on?" question of the app uses a shorter one.
    /// </summary>
    public async Task<ConnectResult> ProbeAsync(Uri address, CancellationToken cancellationToken, TimeSpan? limit = null)
    {
        using var timeLimit = new CancellationTokenSource(limit ?? Timeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeLimit.Token);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(address, "api/v1/server/info"));
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token);

            // 503 = "the server is there, but not working right now" (task 4.2b: its library disk is missing, or it is another
            // library). For the phone that is "the server is off", NOT "this is another server": the saved login stays.
            if (response.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable)
            {
                return Failed(ConnectProblem.CannotReach, ConnectTexts.CannotReach(address), address);
            }

            var info = response.IsSuccessStatusCode ? await ReadInfoAsync(response, linked.Token) : null;
            return Judge(address, info);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failed(ConnectProblem.CannotReach, ConnectTexts.CannotReach(address), address); // the time limit
        }
        catch (PlainHttpNotAllowedException)
        {
            return Failed(ConnectProblem.PlainHttpOnInternet, HomeNetwork.PlainHttpMessage, address);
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
