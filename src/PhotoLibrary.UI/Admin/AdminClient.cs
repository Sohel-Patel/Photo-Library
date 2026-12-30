using System.Net.Http.Json;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Contracts.Admin.Recovery;
using PhotoLibrary.Contracts.Admin.Users;
using PhotoLibrary.Contracts.Invites;
using PhotoLibrary.UI.Setup;

namespace PhotoLibrary.UI.Admin;

/// <summary>
/// The API calls of the admin's pages (task 4.6e): the users list, quota, turn off and on, new password, sign out, delete,
/// and the library report. Every call gives an <see cref="ApiOutcome"/>: a call that cannot reach the server does not throw.
/// </summary>
public sealed class AdminClient(HttpClient http)
{
    public Task<ApiOutcome<List<AdminUserItem>>> GetUsersAsync(CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<List<AdminUserItem>>(() => http.GetAsync("api/v1/admin/users", cancellationToken), cancellationToken);

    public Task<ApiOutcome<AdminOverviewResponse>> GetOverviewAsync(CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<AdminOverviewResponse>(() => http.GetAsync("api/v1/admin/overview", cancellationToken), cancellationToken);

    /// <summary>Which phones are encrypted, and the switch (task 5.4g).</summary>
    public Task<ApiOutcome<EncryptionResponse>> GetEncryptionAsync(CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<EncryptionResponse>(() => http.GetAsync("api/v1/admin/encryption", cancellationToken), cancellationToken);

    /// <summary>409: it cannot be turned on now (the title says why).</summary>
    public Task<ApiOutcome<Unit>> SetOnlyEncryptedAsync(bool onlyEncrypted, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<Unit>(
            () => http.PutAsJsonAsync("api/v1/admin/encryption", new SetEncryptedOnlyRequest { OnlyEncrypted = onlyEncrypted }, cancellationToken),
            cancellationToken);

    /// <summary>The admin knows about the new security key; the warning comes back only when the key changes again (task 5.4g).</summary>
    public Task<ApiOutcome<Unit>> CloseNewKeyWarningAsync(CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<Unit>(() => http.PostAsync("api/v1/admin/new-key-warning/close", content: null, cancellationToken), cancellationToken);

    /// <summary>Is there a recovery code for the admin, and since when (task 4.10). Never the code.</summary>
    public Task<ApiOutcome<RecoveryCodeStatusResponse>> GetRecoveryCodeStatusAsync(CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<RecoveryCodeStatusResponse>(() => http.GetAsync("api/v1/admin/recovery-code", cancellationToken), cancellationToken);

    /// <summary>A new recovery code after the current password (task 4.10). The old code stops working.</summary>
    public Task<ApiOutcome<MakeRecoveryCodeResponse>> MakeRecoveryCodeAsync(string currentPassword, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<MakeRecoveryCodeResponse>(
            () => http.PostAsJsonAsync("api/v1/admin/recovery-code", new MakeRecoveryCodeRequest { CurrentPassword = currentPassword }, cancellationToken),
            cancellationToken);

    public Task<ApiOutcome<LibraryReportResponse>> GetReportAsync(CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<LibraryReportResponse>(() => http.GetAsync("api/v1/admin/library-report", cancellationToken), cancellationToken);

    /// <summary>Sets the member's storage limit in bytes, or removes it (null).</summary>
    public Task<ApiOutcome<Unit>> SetQuotaAsync(Guid userId, long? quotaBytes, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<Unit>(
            () => http.PutAsJsonAsync($"api/v1/admin/users/{userId:D}/quota", new SetQuotaRequest { QuotaBytes = quotaBytes }, cancellationToken),
            cancellationToken);

    public Task<ApiOutcome<Unit>> DisableAsync(Guid userId, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<Unit>(() => http.PostAsync($"api/v1/admin/users/{userId:D}/disable", content: null, cancellationToken), cancellationToken);

    public Task<ApiOutcome<Unit>> EnableAsync(Guid userId, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<Unit>(() => http.PostAsync($"api/v1/admin/users/{userId:D}/enable", content: null, cancellationToken), cancellationToken);

    public Task<ApiOutcome<Unit>> ResetPasswordAsync(Guid userId, string newPassword, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<Unit>(
            () => http.PostAsJsonAsync($"api/v1/admin/users/{userId:D}/password", new ResetPasswordRequest { NewPassword = newPassword }, cancellationToken),
            cancellationToken);

    public Task<ApiOutcome<SignOutResponse>> SignOutAsync(Guid userId, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<SignOutResponse>(() => http.PostAsync($"api/v1/admin/users/{userId:D}/sign-out", content: null, cancellationToken), cancellationToken);

    public Task<ApiOutcome<Unit>> DeleteAsync(Guid userId, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<Unit>(() => http.DeleteAsync($"api/v1/admin/users/{userId:D}", cancellationToken), cancellationToken);

    // ---- invites (task 4.6f) ----

    /// <summary>Makes an invite. A blank label is sent as "no label". 409 means: no address a phone could use.</summary>
    public Task<ApiOutcome<InviteCreatedResponse>> CreateInviteAsync(string? label, CancellationToken cancellationToken)
    {
        var text = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        return ApiOutcome.SendAsync<InviteCreatedResponse>(
            () => http.PostAsJsonAsync("api/v1/admin/invites", new InviteCreateRequest { Label = text }, cancellationToken), cancellationToken);
    }

    /// <summary>Open and recent invites. Never the secret code.</summary>
    public Task<ApiOutcome<List<InviteListItem>>> GetInvitesAsync(CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<List<InviteListItem>>(() => http.GetAsync("api/v1/admin/invites", cancellationToken), cancellationToken);

    /// <summary>Cancels an invite nobody used yet (409: a phone used it already).</summary>
    public Task<ApiOutcome<Unit>> CancelInviteAsync(Guid inviteId, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<Unit>(() => http.DeleteAsync($"api/v1/admin/invites/{inviteId:D}", cancellationToken), cancellationToken);
}
