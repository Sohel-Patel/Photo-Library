using System.ComponentModel.DataAnnotations;

namespace PhotoLibrary.Contracts.Auth;

/// <summary>Body of <c>POST /api/v1/setup</c>: the first account, which becomes the admin.</summary>
public sealed class SetupRequest
{
    [Required, MaxLength(50)]
    public string UserName { get; init; } = "";

    /// <summary>The minimum length comes from the server config (Auth:MinPasswordLength).</summary>
    [Required, MaxLength(128)]
    public string Password { get; init; } = "";
}
