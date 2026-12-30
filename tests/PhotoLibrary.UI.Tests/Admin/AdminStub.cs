using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PhotoLibrary.Contracts.Admin.Users;
using PhotoLibrary.Contracts.Auth;

namespace PhotoLibrary.UI.Tests.Admin;

/// <summary>A pretend server for the admin's users page and the change-password page. It keeps a small list of accounts.</summary>
internal sealed class AdminStub : HttpMessageHandler
{
    public static readonly Guid AdminId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid AnnaId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    public static readonly Guid BenId = Guid.Parse("cccccccc-0000-0000-0000-000000000003");

    public List<AdminUserItem> Users { get; set; } =
    [
        new(AdminId, "boss", Roles.Admin, true, 0, 0, 0, 0, null, null, 1, null, false, "The admin account cannot be deleted."),
        new(AnnaId, "Anna", Roles.User, true, 10, 2, 1, 12L * 1024 * 1024 * 1024, 20L * 1024 * 1024 * 1024, new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero), 2, null, false,
            "This account still has 13 photos and videos (1 in the trash). Turn it off instead."),
        new(BenId, "Ben", Roles.User, true, 0, 0, 0, 0, null, null, 0, null, true, null),
    ];

    /// <summary>Every request, for example "PUT /api/v1/admin/users/{id}/quota".</summary>
    public List<string> Log { get; } = [];

    /// <summary>The last body sent, as JSON text.</summary>
    public string? LastBody { get; private set; }

    /// <summary>Set to make the next change answer with this status and title (a 400 uses <see cref="FieldError"/> too).</summary>
    public (HttpStatusCode Status, string Title)? Fail { get; set; }

    /// <summary>A "newPassword" or "currentPassword" problem to answer a 400 with.</summary>
    public (string Field, string Message)? FieldError { get; set; }

    public bool IsDown { get; set; }

    /// <summary>What <c>GET admin/recovery-code</c> answers (task 4.10).</summary>
    public bool HasRecoveryCode { get; set; } = true;

    /// <summary>What <c>GET admin/encryption</c> answers (task 5.4g).</summary>
    public PhotoLibrary.Contracts.Admin.EncryptionResponse Encryption { get; set; } = new(
        true, false, [new("Ben", "Ben's phone", false, null), new("Anna", "Anna's phone", true, null)], 5090);

    public List<string> Warnings { get; set; } = [];

    public string? NewKeyWarning { get; set; }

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
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken); // the list reads that follow a change must not hide its body
        }

        if (request.Method == HttpMethod.Get && path == "/api/v1/admin/users")
        {
            return Json(Users);
        }

        if (request.Method == HttpMethod.Get && path == "/api/v1/admin/overview")
        {
            return Json(new AdminOverviewResponse(100L * 1024 * 1024 * 1024, 12L * 1024 * 1024 * 1024, 500, 5, Users.Count, Warnings, NewKeyWarning));
        }

        if (request.Method == HttpMethod.Get && path == "/api/v1/admin/encryption")
        {
            return Json(Encryption);
        }

        if (request.Method == HttpMethod.Get && path == "/api/v1/admin/recovery-code")
        {
            return Json(new PhotoLibrary.Contracts.Admin.Recovery.RecoveryCodeStatusResponse(HasRecoveryCode, HasRecoveryCode ? new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc) : null));
        }

        if (Fail is { } fail)
        {
            Fail = null;
            return Problem(fail.Status, fail.Title);
        }

        if (FieldError is { } field)
        {
            FieldError = null;
            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = JsonContent.Create(new { title = "One or more validation errors occurred.", status = 400, errors = new Dictionary<string, string[]> { [field.Field] = [field.Message] } }),
            };
        }

        if (request.Method == HttpMethod.Put && path == "/api/v1/admin/encryption")
        {
            Encryption = Encryption with { OnlyEncrypted = JsonDocument.Parse(LastBody!).RootElement.GetProperty("onlyEncrypted").GetBoolean() };
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        if (request.Method == HttpMethod.Post && path == "/api/v1/admin/new-key-warning/close")
        {
            Warnings = [.. Warnings.Where(w => w != NewKeyWarning)];
            NewKeyWarning = null;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        if (path == "/api/v1/auth/password")
        {
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries); // api v1 admin users {id} [action]
        if (parts.Length >= 5 && Guid.TryParse(parts[4], out var id))
        {
            var index = Users.FindIndex(u => u.Id == id);
            var action = parts.Length > 5 ? parts[5] : "";
            switch (request.Method.Method, action)
            {
                case ("PUT", "quota"):
                    Users[index] = Users[index] with { QuotaBytes = JsonDocument.Parse(LastBody!).RootElement.GetProperty("quotaBytes") is { ValueKind: JsonValueKind.Number } n ? n.GetInt64() : null };
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                case ("POST", "disable"):
                    Users[index] = Users[index] with { Enabled = false };
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                case ("POST", "enable"):
                    Users[index] = Users[index] with { Enabled = true };
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                case ("POST", "password"):
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                case ("POST", "sign-out"):
                    return Json(new SignOutResponse(Users[index].PhoneCount));
                case ("DELETE", ""):
                    Users.RemoveAt(index);
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private static HttpResponseMessage Problem(HttpStatusCode status, string title) =>
        new(status) { Content = JsonContent.Create(new { title, status = (int)status }) };
}
