using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.VisualChecks;

/// <summary>One request that a phone sent to a pretend server.</summary>
public sealed record PretendRequest(string Line, IReadOnlyList<string> Headers, string Body)
{
    /// <summary>
    /// The rule of task 4.9d for a FOUND address: it gets the proof question and nothing else. Null when this request is one; otherwise what is wrong
    /// (the words name the header, never its value).
    /// </summary>
    public string? Problem()
    {
        if (!Line.StartsWith("POST /api/v1/server/prove ", StringComparison.Ordinal))
        {
            return "another request than the proof question: " + Line;
        }

        // What an HTTP library always sends. Anything else could carry something private.
        string[] normal = ["Host", "Content-Type", "Content-Length", "Transfer-Encoding", "Connection", "Accept-Encoding", "User-Agent"];
        var other = Headers.Select(header => header.Split(':')[0].Trim()).FirstOrDefault(name => !normal.Contains(name, StringComparer.OrdinalIgnoreCase));
        if (other is not null)
        {
            return "a header that does not belong there: " + other;
        }

        try
        {
            using var body = JsonDocument.Parse(Body);
            var names = body.RootElement.EnumerateObject().Select(property => property.Name).ToList();
            return names is ["random"] && body.RootElement.GetProperty("random").GetBytesFromBase64().Length == ServerProof.RandomBytes
                ? null
                : "more than a random number in the question";
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException)
        {
            return "a body that is not the proof question";
        }
    }
}

/// <summary>
/// A fake PhotoLibrary server for check 4.9 (parts B and C): it writes down everything a phone sends. Without a key it answers
/// 404. With a key it signs the proof honestly for its own address, but with ITS key (a reinstalled server, or a stranger). With an answer
/// function it says whatever that gives (an old proof, or one it fetched from the real server).
/// It listens on this computer only, or in Part B on one port of the home network.
/// Plain TCP, because Windows' own web listener refuses requests that name another host than "localhost".
/// </summary>
public sealed class PretendFoundServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<PretendRequest> _requests = [];
    private readonly IPAddress _calledAs;
    private readonly Guid _serverId;
    private readonly ECDsa? _signWith;
    private readonly Func<string, Task<byte[]?>>? _answer;
    private readonly byte[] _startNumber = RandomNumberGenerator.GetBytes(ServerProof.StartNumberBytes);
    private readonly Task _loop;
    private readonly X509Certificate2? _certificate;

    /// <param name="calledAs">The address the phone calls it by (the emulator reaches this computer as 10.0.2.2).</param>
    /// <param name="answer">Gets the body of a proof question and gives the body of the answer.</param>
    /// <param name="homePort">Listen on this port for the whole home network (the firewall must allow it).</param>
    public PretendFoundServer(IPAddress calledAs, Guid serverId, ECDsa? signWith = null, Func<string, Task<byte[]?>>? answer = null, int? homePort = null, bool encrypted = false)
    {
        _certificate = encrypted ? CertificateOf(signWith ?? throw new ArgumentNullException(nameof(signWith))) : null;
        _listener = homePort is { } port ? new TcpListener(IPAddress.Any, port) : new TcpListener(IPAddress.Loopback, 0);
        _answer = answer;
        _calledAs = calledAs;
        _serverId = serverId;
        _signWith = signWith;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loop = Task.Run(RunAsync);
    }

    public int Port { get; }

    public IReadOnlyList<PretendRequest> Requests
    {
        get
        {
            lock (_requests)
            {
                return [.. _requests];
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _loop;
        _stop.Dispose();
        _certificate?.Dispose();
    }

    /// <summary>A certificate of the fake's own key, like a stranger would make one. Windows wants the key from a PFX.</summary>
    private static X509Certificate2 CertificateOf(ECDsa key)
    {
        var request = new CertificateRequest("CN=PhotoLibrary", key, HashAlgorithmName.SHA256);
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    private async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = AnswerAsync(client);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }
        }
    }

    private async Task AnswerAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(10));
                Stream stream = client.GetStream();
                await using var tls = _certificate is null ? null : new SslStream(stream);
                if (tls is not null)
                {
                    // A phone that knows the real server's key ends this handshake: no request comes through.
                    await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, limit.Token);
                    stream = tls;
                }

                if (await ReadAsync(stream, limit.Token) is not { } request)
                {
                    return;
                }

                lock (_requests)
                {
                    _requests.Add(request);
                }

                var body = request.Problem() is not null ? null
                    : _answer is not null ? await _answer(request.Body)
                    : _signWith is not null ? Sign(request.Body)
                    : null;
                var head = $"HTTP/1.1 {(body is null ? "404 Not Found" : "200 OK")}\r\nContent-Type: application/json\r\nContent-Length: {body?.Length ?? 0}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head), limit.Token);
                await stream.WriteAsync(body ?? [], limit.Token);
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or SocketException or ObjectDisposedException or HttpRequestException
                or System.Security.Authentication.AuthenticationException)
            {
                // The phone went away (or the real server did not answer the fake that passes the question on).
            }
        }
    }

    private byte[] Sign(string body)
    {
        var random = JsonSerializer.Deserialize<ServerProofRequest>(body, JsonSerializerOptions.Web)!.Random;
        var message = ServerProof.BuildMessage(random, _serverId, _calledAs, Port, _startNumber);
        return JsonSerializer.SerializeToUtf8Bytes(
            new ServerProofResponse(_signWith!.SignData(message, HashAlgorithmName.SHA256), _startNumber), JsonSerializerOptions.Web);
    }

    /// <summary>Reads one request (also with a "chunked" body, which Android's HTTP code may use). Null when it is cut off or far too big.</summary>
    internal static async Task<PretendRequest?> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var bytes = new List<byte>();
        var chunk = new byte[4096];
        while (bytes.Count < 64 * 1024)
        {
            if (Parse(Encoding.Latin1.GetString([.. bytes])) is { } request)
            {
                return request;
            }

            var read = await stream.ReadAsync(chunk, cancellationToken);
            if (read == 0)
            {
                return null;
            }

            bytes.AddRange(chunk.AsSpan(0, read));
        }

        return null;
    }

    private static PretendRequest? Parse(string text)
    {
        var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (end < 0)
        {
            return null;
        }

        var lines = text[..end].Split("\r\n");
        var body = text[(end + 4)..];
        string? Header(string name) => lines.Skip(1).FirstOrDefault(line => line.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))?[(name.Length + 1)..].Trim();

        if (string.Equals(Header("Transfer-Encoding"), "chunked", StringComparison.OrdinalIgnoreCase))
        {
            return body.EndsWith("0\r\n\r\n", StringComparison.Ordinal) ? new PretendRequest(lines[0], [.. lines.Skip(1)], Unchunk(body)) : null;
        }

        var length = int.TryParse(Header("Content-Length"), out var number) ? number : 0;
        return body.Length >= length ? new PretendRequest(lines[0], [.. lines.Skip(1)], body[..length]) : null;
    }

    private static string Unchunk(string body)
    {
        var result = new StringBuilder();
        while (true)
        {
            var line = body.IndexOf("\r\n", StringComparison.Ordinal);
            var size = Convert.ToInt32(body[..line], 16);
            if (size == 0)
            {
                return result.ToString();
            }

            result.Append(body, line + 2, size);
            body = body[(line + 2 + size + 2)..];
        }
    }
}
