using System.Net;
using System.Net.Http.Json;
using PhotoLibrary.Contracts.Admin.Recovery;
using PhotoLibrary.Contracts.Auth;

namespace PhotoLibrary.UI.Tests.Admin;

/// <summary>A pretend server for the recovery code (task 4.10): "Forgot password?" and the admin's "Make a new recovery code".</summary>
internal sealed class RecoveryStub : HttpMessageHandler
{
    public const string AdminName = "admin";
    public const string RightCode = "7K2M-QX9D-HT4R-8BNE-3WZC";
    public const string NextCode = "AAAA-BBBB-CCCC-DDDD-EEEE";
    public const string AdminPassword = "right password";

    public List<string> Log { get; } = [];

    public bool IsDown { get; set; }

    public bool TooManyTries { get; set; }

    public int MinPasswordLength { get; set; } = 8;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (IsDown)
        {
            throw new HttpRequestException("The server is off.");
        }

        var path = request.RequestUri!.AbsolutePath;
        Log.Add($"{request.Method} {path}");

        if (TooManyTries)
        {
            return Problem(HttpStatusCode.TooManyRequests, "Too many tries. Wait a minute and try again.");
        }

        if (request.Method == HttpMethod.Post && path == "/api/v1/auth/recover")
        {
            var body = (await request.Content!.ReadFromJsonAsync<RecoverRequest>(cancellationToken))!;
            if (body.NewPassword.Length < MinPasswordLength)
            {
                return Field("newPassword", $"Passwords must be at least {MinPasswordLength} characters.");
            }

            return body.UserName == AdminName && body.RecoveryCode == RightCode
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new RecoverResponse(NextCode)) }
                : Problem(HttpStatusCode.BadRequest, RecoveryTexts.NotRight);
        }

        if (request.Method == HttpMethod.Get && path == "/api/v1/admin/recovery-code")
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new RecoveryCodeStatusResponse(false, null)) };
        }

        if (request.Method == HttpMethod.Post && path == "/api/v1/admin/recovery-code")
        {
            var body = (await request.Content!.ReadFromJsonAsync<MakeRecoveryCodeRequest>(cancellationToken))!;
            return body.CurrentPassword == AdminPassword
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new MakeRecoveryCodeResponse(NextCode)) }
                : Field("currentPassword", "The current password is not right.");
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Problem(HttpStatusCode status, string title) =>
        new(status) { Content = JsonContent.Create(new { title, status = (int)status }, mediaType: new("application/problem+json")) };

    private static HttpResponseMessage Field(string field, string message) =>
        new(HttpStatusCode.BadRequest)
        {
            Content = JsonContent.Create(new { title = "One or more validation errors occurred.", status = 400, errors = new Dictionary<string, string[]> { [field] = [message] } }),
        };
}
