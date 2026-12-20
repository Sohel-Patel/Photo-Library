namespace PhotoLibrary.Contracts.Auth;

/// <summary>Answer of <c>GET /api/v1/auth/me</c>: who is logged in.</summary>
public sealed record CurrentUserResponse(Guid UserId, string UserName, string Role, Guid DeviceId)
{
    /// <summary>The member's storage limit in bytes. Null: no limit (and always null for the admin, who has no library).</summary>
    public long? QuotaBytes { get; init; }
}
