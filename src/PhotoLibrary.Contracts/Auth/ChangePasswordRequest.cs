using System.ComponentModel.DataAnnotations;

namespace PhotoLibrary.Contracts.Auth;

/// <summary>Body of <c>POST /api/v1/auth/password</c>: a person changes their OWN password (every account, admin too).</summary>
public sealed class ChangePasswordRequest
{
    [Required, MaxLength(128)]
    public string CurrentPassword { get; init; } = "";

    [Required, MaxLength(128)]
    public string NewPassword { get; init; } = "";
}
