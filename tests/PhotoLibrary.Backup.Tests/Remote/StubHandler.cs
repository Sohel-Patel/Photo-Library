namespace PhotoLibrary.Backup.Tests.Remote;

/// <summary>A pretend network with no server behind it: the test says what comes back for each request.</summary>
internal sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
{
    public List<string> Requests { get; } = [];

    public static StubHandler Always(HttpStatusCode status, string body = "", string contentType = "text/plain") =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, contentType) }));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (Requests)
        {
            Requests.Add($"{request.Method} {request.RequestUri}");
        }

        return answer(request, cancellationToken);
    }

    public HttpClient ToClient() => new(this) { BaseAddress = new Uri("http://server.test/") };
}
