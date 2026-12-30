namespace PhotoLibrary.Contracts.Admin;

/// <summary>Answer of <c>GET /api/v1/admin/encryption</c> (task 5.4g): which phones use an encrypted connection, and the switch.</summary>
/// <param name="IsRunning">The server's encrypted port answers now.</param>
/// <param name="OnlyEncrypted">The switch "Only encrypted connections for phones".</param>
/// <param name="Phones">Every phone that is logged in now. No browsers.</param>
/// <param name="HttpPort">The normal port: the web page on the server PC is <c>http://localhost:HttpPort</c>.</param>
public sealed record EncryptionResponse(bool IsRunning, bool OnlyEncrypted, IReadOnlyList<PhoneConnection> Phones, int HttpPort);

/// <param name="UserName">The member the phone belongs to.</param>
/// <param name="PhoneName">The name the phone gave itself.</param>
/// <param name="IsEncrypted">Its last login or renewal came over an encrypted connection.</param>
public sealed record PhoneConnection(string UserName, string PhoneName, bool IsEncrypted, DateTimeOffset? LastSeenUtc);

/// <summary>Body of <c>PUT /api/v1/admin/encryption</c>.</summary>
public sealed class SetEncryptedOnlyRequest
{
    public bool OnlyEncrypted { get; init; }
}
