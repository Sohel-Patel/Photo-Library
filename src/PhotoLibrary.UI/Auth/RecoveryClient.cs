using System.Net.Http.Json;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.UI.Setup;

namespace PhotoLibrary.UI.Auth;

/// <summary>
/// The one API call of "Forgot password?" (task 4.10): <c>POST auth/recover</c>. Nobody is logged in, so it uses a plain
/// HttpClient with no token. It never throws for an unreachable server.
/// </summary>
public sealed class RecoveryClient(HttpClient http)
{
    public Task<ApiOutcome<RecoverResponse>> RecoverAsync(string userName, string code, string newPassword, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<RecoverResponse>(
            () => http.PostAsJsonAsync(
                "api/v1/auth/recover",
                new RecoverRequest { UserName = userName, RecoveryCode = code, NewPassword = newPassword },
                cancellationToken),
            cancellationToken);
}
