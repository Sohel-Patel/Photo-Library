using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PhotoLibrary.Contracts.Invites;

namespace PhotoLibrary.UI.Tests.Admin;

/// <summary>A pretend server for the admin's invites page. It keeps the list of invites and says what happened to each.</summary>
internal sealed class InviteStub(TimeProvider clock) : HttpMessageHandler
{
    public const string SecretCode = "SECRET-INVITE-CODE-1";

    private int _made;

    public List<InviteListItem> Items { get; } = [];

    /// <summary>Every request, for example "POST /api/v1/admin/invites".</summary>
    public List<string> Log { get; } = [];

    /// <summary>The last body sent, as JSON text.</summary>
    public string? LastBody { get; private set; }

    /// <summary>Set to make "make an invite" fail with this status and title.</summary>
    public (HttpStatusCode Status, string Title)? CreateFails { get; set; }

    public bool IsDown { get; set; }

    public int InvitesMade => _made;

    public static string LinkOf(int number) => $"http://192.168.1.20:5080/invite#v=1&id=00000000000000000000000000000001&code={SecretCode}{number}";

    /// <summary>A phone used the invite and made the member <paramref name="userName"/>.</summary>
    public void MarkUsed(Guid id, string userName) => Replace(id, item => item with { State = InviteStates.Used, UsedByUserName = userName });

    public void MarkExpired(Guid id) => Replace(id, item => item with { State = InviteStates.Expired });

    private void Replace(Guid id, Func<InviteListItem, InviteListItem> change)
    {
        var index = Items.FindIndex(i => i.Id == id);
        Items[index] = change(Items[index]);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (IsDown)
        {
            throw new HttpRequestException("The server is off.");
        }

        var path = request.RequestUri!.AbsolutePath;
        Log.Add($"{request.Method} {path}");
        if (request.Method != HttpMethod.Get)
        {
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        }

        if (request.Method == HttpMethod.Post && path == "/api/v1/admin/invites")
        {
            if (CreateFails is { } fail)
            {
                return Problem(fail.Status, fail.Title);
            }

            var label = JsonDocument.Parse(LastBody ?? "{}").RootElement.TryGetProperty("label", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            _made++;
            var id = Guid.Parse($"00000000-0000-0000-0000-{_made:D12}");
            var ends = clock.GetUtcNow().AddMinutes(60);
            Items.Add(new InviteListItem(id, label, clock.GetUtcNow(), ends, InviteStates.Waiting, null));
            return new HttpResponseMessage(HttpStatusCode.Created) { Content = JsonContent.Create(new InviteCreatedResponse(id, LinkOf(_made), ["http://192.168.1.20:5080"], ends)) };
        }

        if (request.Method == HttpMethod.Get && path == "/api/v1/admin/invites")
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Items) };
        }

        if (request.Method == HttpMethod.Delete && path.StartsWith("/api/v1/admin/invites/", StringComparison.Ordinal))
        {
            var id = Guid.Parse(path[(path.LastIndexOf('/') + 1)..]);
            var item = Items.FirstOrDefault(i => i.Id == id);
            if (item is null)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (item.State == InviteStates.Used)
            {
                return Problem(HttpStatusCode.Conflict, "This invite was already used.");
            }

            Replace(id, i => i with { State = InviteStates.Cancelled });
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Problem(HttpStatusCode status, string title) =>
        new(status) { Content = JsonContent.Create(new { title, status = (int)status }, options: null, mediaType: new System.Net.Http.Headers.MediaTypeHeaderValue("application/problem+json")) };
}
