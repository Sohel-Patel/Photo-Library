using System.ComponentModel.DataAnnotations;

namespace PhotoLibrary.Contracts.Auth;

/// <summary>Body of <c>POST /api/v1/auth/refresh</c>.</summary>
public sealed class RefreshRequest
{
    [Required, MaxLength(200)]
    public string RefreshToken { get; init; } = "";
}
