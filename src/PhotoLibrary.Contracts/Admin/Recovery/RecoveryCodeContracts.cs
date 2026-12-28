using System.ComponentModel.DataAnnotations;

namespace PhotoLibrary.Contracts.Admin.Recovery;

/// <summary>The answer of <c>GET /api/v1/admin/recovery-code</c>: is there a code, and since when. Never the code or its hash.</summary>
public sealed record RecoveryCodeStatusResponse(bool HasCode, DateTime? CreatedAtUtc);

/// <summary>Body of <c>POST /api/v1/admin/recovery-code</c>: making a new code needs the admin's current password (Q3).</summary>
public sealed class MakeRecoveryCodeRequest
{
    [Required, MaxLength(128)]
    public string CurrentPassword { get; init; } = "";
}

/// <summary>The answer of <c>POST /api/v1/admin/recovery-code</c>: the new code, shown once. The old one stopped working.</summary>
public sealed record MakeRecoveryCodeResponse(string Code);
