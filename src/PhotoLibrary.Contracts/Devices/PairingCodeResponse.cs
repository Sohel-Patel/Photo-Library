namespace PhotoLibrary.Contracts.Devices;

/// <summary>Answer of <c>POST /api/v1/devices/pairing-codes</c>: a new one-time code, ready to be shown as a QR code.</summary>
/// <param name="Id">Names the code for <c>GET</c> and <c>DELETE</c> (it is NOT the code itself and cannot pair a phone).</param>
/// <param name="PairingLink">
/// The text of the QR code: a web link whose part after "#" holds the server id and the secret code
/// (a browser never sends that part to a server). The page draws it as a QR code; it must not log or store it.
/// </param>
/// <param name="Addresses">The addresses a phone may try, in plain text (for a person who types the address instead).</param>
/// <param name="ExpiresAtUtc">After this moment the code is refused.</param>
public sealed record PairingCodeResponse(Guid Id, string PairingLink, IReadOnlyList<string> Addresses, DateTimeOffset ExpiresAtUtc);
