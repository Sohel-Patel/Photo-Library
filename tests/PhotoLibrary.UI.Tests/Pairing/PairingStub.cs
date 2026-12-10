using System.Net;
using System.Net.Http.Json;
using PhotoLibrary.Contracts.Devices;

namespace PhotoLibrary.UI.Tests.Pairing;

/// <summary>A pretend server for the "Connect a phone" page. It keeps one code and says what happened to it.</summary>
internal sealed class PairingStub : HttpMessageHandler
{
    public static readonly Guid CodeId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid PhoneId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public const string SecretLink = "http://192.168.1.20:5080/pair#v=1&id=00000000000000000000000000000001&code=SECRET-CODE-SECRET-1";

    private readonly TimeProvider _clock;

    public PairingStub(TimeProvider clock) => _clock = clock;

    /// <summary>What <c>GET pairing-codes/{id}</c> answers: Waiting, Used, Expired or Cancelled.</summary>
    public string State { get; set; } = PairingCodeStates.Waiting;

    public string? DeviceName { get; set; } = "Galaxy S21 FE";

    /// <summary>Set to make "make a code" fail with this status and title.</summary>
    public (HttpStatusCode Status, string Title)? CreateFails { get; set; }

    public bool IsDown { get; set; }

    public HttpStatusCode LogOutDeviceStatus { get; set; } = HttpStatusCode.NoContent;

    public int CodesMade { get; private set; }

    /// <summary>Every request, for example "POST /api/v1/devices/pairing-codes".</summary>
    public List<string> Log { get; } = [];

    public int StatusCalls => Log.Count(line => line.StartsWith("GET ", StringComparison.Ordinal));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (IsDown)
        {
            throw new HttpRequestException("The server is off.");
        }

        var path = request.RequestUri!.AbsolutePath;
        Log.Add($"{request.Method} {path}");

        if (request.Method == HttpMethod.Post && path == "/api/v1/devices/pairing-codes")
        {
            if (CreateFails is { } fail)
            {
                return Task.FromResult(Problem(fail.Status, fail.Title));
            }

            CodesMade++;
            State = PairingCodeStates.Waiting;
            var created = new PairingCodeResponse(CodeId, SecretLink, ["http://192.168.1.20:5080"], _clock.GetUtcNow().AddMinutes(10));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created) { Content = JsonContent.Create(created) });
        }

        if (request.Method == HttpMethod.Get && path == $"/api/v1/devices/pairing-codes/{CodeId:D}")
        {
            var used = State == PairingCodeStates.Used;
            var status = new PairingCodeStatusResponse(State, used ? PhoneId : null, used ? DeviceName : null, _clock.GetUtcNow().AddMinutes(1));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(status) });
        }

        if (request.Method == HttpMethod.Delete && path == $"/api/v1/devices/pairing-codes/{CodeId:D}")
        {
            State = PairingCodeStates.Cancelled;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }

        if (request.Method == HttpMethod.Delete && path == $"/api/v1/devices/{PhoneId:D}")
        {
            return Task.FromResult(LogOutDeviceStatus == HttpStatusCode.NoContent
                ? new HttpResponseMessage(HttpStatusCode.NoContent)
                : Problem(LogOutDeviceStatus, "Nope."));
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private static HttpResponseMessage Problem(HttpStatusCode status, string title) =>
        new(status) { Content = JsonContent.Create(new { title, status = (int)status }, options: null, mediaType: new System.Net.Http.Headers.MediaTypeHeaderValue("application/problem+json")) };
}
