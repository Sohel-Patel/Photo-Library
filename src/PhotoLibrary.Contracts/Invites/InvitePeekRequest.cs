using System.ComponentModel.DataAnnotations;

namespace PhotoLibrary.Contracts.Invites;

/// <summary>Body of <c>POST /api/v1/invites/peek</c> (no login): "is this invite still good?". Changes nothing.</summary>
public sealed class InvitePeekRequest
{
    /// <summary>The secret code from the QR code. (A longer limit than a real code, so a wrong length is answered "not valid", not "bad request".)</summary>
    [Required, MaxLength(200)]
    public string Code { get; init; } = "";
}

/// <summary>Answer of <c>POST /api/v1/invites/peek</c>: what the phone shows before the person types a name and a password.</summary>
/// <param name="ServerName">The name of this server.</param>
/// <param name="ExpiresAtUtc">When the invite stops working.</param>
/// <param name="MinPasswordLength">The shortest password the server accepts.</param>
public sealed record InvitePeekResponse(string ServerName, DateTimeOffset ExpiresAtUtc, int MinPasswordLength);
