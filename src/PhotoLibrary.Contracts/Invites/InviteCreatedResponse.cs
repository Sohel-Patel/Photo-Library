namespace PhotoLibrary.Contracts.Invites;

/// <summary>Answer of <c>POST /api/v1/admin/invites</c>: a new invite, ready to be shown as a QR code.</summary>
/// <param name="Id">Names the invite for the list and for cancelling. It is NOT the code and cannot make an account.</param>
/// <param name="InviteLink">
/// The text of the QR code: a web link whose part after "#" holds the server id and the secret code
/// (a browser never sends that part to a server). The page draws it as a QR code; it must not log or store it.
/// </param>
/// <param name="Addresses">The addresses a phone may try, in plain text.</param>
/// <param name="ExpiresAtUtc">After this moment the invite is refused.</param>
public sealed record InviteCreatedResponse(Guid Id, string InviteLink, IReadOnlyList<string> Addresses, DateTimeOffset ExpiresAtUtc);
