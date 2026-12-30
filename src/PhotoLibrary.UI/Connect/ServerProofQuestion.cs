using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.UI.Connect;

/// <summary>The answer to "prove that you are my server".</summary>
/// <param name="Refusal"><see cref="Refusal.None"/>: the proof is right.</param>
/// <param name="StartNumber">With a right proof: the server's start number (two running copies of one library have different ones).</param>
public sealed record ProofAnswer(Refusal Refusal, string? StartNumber = null);

/// <summary>
/// Asks a FOUND address to prove that it is the member's server (task 4.9d). This is the first and only thing such an address gets: a random
/// number. The class has its own HttpClient straight on the network, with no token handler, no cookies and no login in reach, so nothing private
/// can be added by mistake.
/// <para>
/// The answer counts only when it comes within <see cref="AnswerLimit"/>, and when it is signed with the saved key for exactly this random number,
/// server id, address and port. The address and port are the ones the app CALLED, never something from the answer. So an old answer, an answer that
/// was passed on from the real server, and an answer for another address are all wrong.
/// </para>
/// </summary>
public sealed class ServerProofQuestion
{
    public static readonly TimeSpan AnswerLimit = TimeSpan.FromSeconds(5);

    public const int MaxAnswerBytes = 4 * 1024;

    private const int SignatureBytes = 64;

    private readonly HttpClient _http;
    private readonly IServerProofChecker _checker;
    private readonly TimeProvider _time;

    /// <param name="network">The handler that really sends. It must not follow redirects (the phone app's does not); a redirect is refused here too.</param>
    public ServerProofQuestion(HttpMessageHandler network, IServerProofChecker checker, TimeProvider time)
    {
        _http = new HttpClient(network, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan }; // the limit is AnswerLimit, below
        _checker = checker;
        _time = time;
    }

    /// <param name="overTls">
    /// True for a server that the phone uses only encrypted (task 5.4d): the connection itself then proves the key, and a wrong key ends it before the
    /// question is sent. The answer is only needed for the start number. Its signature is not looked at: it holds the address that the SERVER sees,
    /// which behind a router or an emulator is another one than the phone called.
    /// </param>
    public async Task<ProofAnswer> AskAsync(
        IPEndPoint endPoint, Guid serverId, byte[] publicKey, CancellationToken cancellationToken, bool overTls = false)
    {
        var random = RandomNumberGenerator.GetBytes(ServerProof.RandomBytes); // new for every question, used once
        var asked = _time.GetTimestamp();

        ServerProofResponse? proof;
        using (var limit = new CancellationTokenSource(AnswerLimit, _time))
        using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token))
        {
            try
            {
                proof = await SendAsync(endPoint, random, overTls ? Convert.ToBase64String(publicKey) : null, linked.Token);
            }
            catch (WrongServerKeyException)
            {
                return new ProofAnswer(Refusal.WrongProof);
            }
            catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
            {
                return new ProofAnswer(Refusal.NoProof); // whatever a stranger sends, or a broken connection: no proof
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new ProofAnswer(Refusal.NoProof); // too slow
            }
        }

        // The phone's running clock decides, also when the time limit above was late (a phone that slept for a moment).
        if (_time.GetElapsedTime(asked) > AnswerLimit
            || proof is not { Signature.Length: SignatureBytes, StartNumber.Length: ServerProof.StartNumberBytes })
        {
            return new ProofAnswer(Refusal.NoProof);
        }

        var message = ServerProof.BuildMessage(random, serverId, endPoint.Address, endPoint.Port, proof.StartNumber);
        return overTls || _checker.IsSignedBy(publicKey, message, proof.Signature)
            ? new ProofAnswer(Refusal.None, Convert.ToHexString(proof.StartNumber))
            : new ProofAnswer(Refusal.WrongProof);
    }

    private async Task<ServerProofResponse?> SendAsync(IPEndPoint endPoint, byte[] random, string? pin, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"{(pin is null ? "http" : "https")}://{endPoint}/api/v1/server/prove"))
        {
            Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new ServerProofRequest { Random = random }, JsonSerializerOptions.Web)),
        };
        ServerKeyRouter.UsePin(request, pin);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var body = await ReadLimitedAsync(response, cancellationToken);

        // Only 200 is an answer. A redirect is not followed.
        return response.StatusCode == HttpStatusCode.OK && body is not null
            ? JsonSerializer.Deserialize<ServerProofResponse>(body, JsonSerializerOptions.Web)
            : null;
    }

    /// <summary>
    /// The body, or null when it is too big. Also read when it is not needed: Android would otherwise finish an unread body with a blocking read
    /// (see <see cref="ServerConnector"/>).
    /// </summary>
    private static async Task<byte[]?> ReadLimitedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[1024];
        int read;
        while ((read = await body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxAnswerBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
