using System.ComponentModel.DataAnnotations;

namespace PhotoLibrary.Contracts.Invites;

/// <summary>
/// Body of <c>POST /api/v1/invites/accept</c> (no login): the new person chooses a name and a password.
/// The answer is a <c>PairResponse</c> (the phone is logged in as the new member).
/// </summary>
public sealed class InviteAcceptRequest
{
    /// <summary>The secret code from the QR code. (A longer limit than a real code, so a wrong length is answered "not valid", not "bad request".)</summary>
    [Required, MaxLength(200)]
    public string Code { get; init; } = "";

    /// <summary>The name of the new account. The rules are in <c>MemberNameRules</c> (3 to 32 characters, and more); a wrong name gets 400 with the words.</summary>
    [MaxLength(100)]
    public string UserName { get; init; } = "";

    [Required, MaxLength(128)]
    public string Password { get; init; } = "";

    /// <summary>A name the person will recognise in the device list, e.g. "Pixel 8".</summary>
    [Required, MaxLength(100)]
    public string DeviceName { get; init; } = "";
}
