using System.Net.Http.Json;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.UI.Setup;

namespace PhotoLibrary.UI.Account;

/// <summary>The one API call of "Change my password": <c>POST auth/password</c>. It never throws for an unreachable server.</summary>
public sealed class PasswordClient(HttpClient http)
{
    public Task<ApiOutcome<Unit>> ChangeAsync(string currentPassword, string newPassword, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<Unit>(
            () => http.PostAsJsonAsync(
                "api/v1/auth/password",
                new ChangePasswordRequest { CurrentPassword = currentPassword, NewPassword = newPassword },
                cancellationToken),
            cancellationToken);
}
