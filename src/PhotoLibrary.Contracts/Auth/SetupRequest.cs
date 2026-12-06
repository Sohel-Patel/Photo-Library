using System.ComponentModel.DataAnnotations;

namespace PhotoLibrary.Contracts.Auth;

/// <summary>
/// Body of <c>POST /api/v1/setup</c>: the first account (which becomes the admin), and the wizard's other choices.
/// Everything is sent together at the end of the wizard, so nothing is half saved.
/// </summary>
public sealed class SetupRequest
{
    /// <summary>The longest server name the server accepts.</summary>
    public const int MaxServerNameLength = 50;

    public const int MaxUserNameLength = 50;

    public const int MaxPasswordLength = 128;

    [Required, MaxLength(MaxUserNameLength)]
    public string UserName { get; init; } = "";

    /// <summary>The minimum length comes from the server config (Auth:MinPasswordLength).</summary>
    [Required, MaxLength(MaxPasswordLength)]
    public string Password { get; init; } = "";

    /// <summary>
    /// The name of this server, 1 to <see cref="MaxServerNameLength"/> characters (it is shown on the login page and
    /// in the top bar). Not sent (null): the computer's name is used.
    /// </summary>
    public string? ServerName { get; init; }

    /// <summary>
    /// The most photos and videos the server stores, in GB (1 or more). Not sent (null): no limit.
    /// Refused when the config file already sets a limit (that one cannot be changed here).
    /// </summary>
    public int? MaxStorageGb { get; init; }
}
