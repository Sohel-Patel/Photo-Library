using System.ComponentModel.DataAnnotations;

namespace PhotoLibrary.Contracts.Auth;

/// <summary>Body of <c>POST /api/v1/auth/login</c>.</summary>
public sealed class LoginRequest
{
    [Required, MaxLength(50)]
    public string UserName { get; init; } = "";

    [Required, MaxLength(128)]
    public string Password { get; init; } = "";

    /// <summary>A name the user will recognise in the device list, e.g. "Pixel 8" or "Chrome on PC".</summary>
    [Required, MaxLength(100)]
    public string DeviceName { get; init; } = "";
}
