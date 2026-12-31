namespace PhotoLibrary.Contracts.Admin;

/// <summary>Answer of <c>GET /api/v1/admin/encryption</c> (task 5.4): the phones that still need the update, and where other devices open the web page.</summary>
/// <param name="PhonesToUpdate">
/// Logged-in phones whose last login or renewal did not come over an encrypted connection: an app older than 0.6.0 cannot connect any more. No browsers.
/// </param>
/// <param name="WebAddresses">
/// <c>https://address:port/</c> of this server for a browser on another device at home. Empty when encrypted connections do not run.
/// </param>
public sealed record EncryptionResponse(IReadOnlyList<PhoneConnection> PhonesToUpdate, IReadOnlyList<string> WebAddresses);

/// <param name="UserName">The member the phone belongs to.</param>
/// <param name="PhoneName">The name the phone gave itself.</param>
public sealed record PhoneConnection(string UserName, string PhoneName, DateTimeOffset? LastSeenUtc);
