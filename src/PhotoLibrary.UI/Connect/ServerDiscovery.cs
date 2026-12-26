using System.Net;

namespace PhotoLibrary.UI.Connect;

/// <summary>
/// Listens for announcements of PhotoLibrary servers on the home network (task 4.9d). The phone app uses Android's own service for it; tests
/// use made-up announcements. Everything it gives is a claim by an unknown computer: <see cref="ServerFinder"/> checks all of it.
/// </summary>
public interface IServerDiscovery
{
    /// <summary>Gives announcements as they come, until <paramref name="cancellationToken"/> is cancelled. Listening must have stopped when the loop ends.</summary>
    IAsyncEnumerable<IFoundAnnouncement> ListenAsync(CancellationToken cancellationToken);
}

/// <summary>One announcement: first only its name; the rest is read on request.</summary>
public interface IFoundAnnouncement
{
    string? Name { get; }

    /// <summary>Asks the network for the address, the port and the text entries. Null when nothing came.</summary>
    Task<AnnouncementDetails?> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>What an announcement says about its server. Nothing in it is checked yet.</summary>
/// <param name="Text">The text entries (DNS TXT), for example <c>id</c>.</param>
public sealed record AnnouncementDetails(IReadOnlyList<IPAddress> Addresses, int Port, IReadOnlyList<KeyValuePair<string, byte[]?>> Text);

/// <summary>The Wi-Fi the phone uses now: its own address there, and how many bits of it name the network (24 for a normal home).</summary>
/// <param name="NetworkId">Android's number for this connection: another one after leaving the Wi-Fi and joining again.</param>
public sealed record WifiNetwork(IPAddress Address, int PrefixLength, long NetworkId);

/// <summary>Tells which Wi-Fi the phone is on.</summary>
public interface ICurrentWifi
{
    /// <summary>Null when the phone's requests do not go over Wi-Fi, when a VPN is on, or when it is not clear.</summary>
    WifiNetwork? Read();
}

/// <summary>Is a running backup waiting for the server? Then the app may look for the server with the screen off (owner's decision Q3).</summary>
public interface IWaitingBackup
{
    bool IsWaitingForServer { get; }
}

/// <summary>
/// Checks signatures (ECDSA P-256 with SHA-256). An interface, because this project is also built for the browser, which has no such code:
/// the real one lives in the phone app.
/// </summary>
public interface IServerProofChecker
{
    /// <summary>True when the bytes are a public key this app can use (SubjectPublicKeyInfo, P-256).</summary>
    bool IsUsableKey(byte[] publicKey);

    /// <summary>True when <paramref name="signature"/> (64 bytes) over <paramref name="message"/> was made with the private half of the key. Never throws.</summary>
    bool IsSignedBy(byte[] publicKey, byte[] message, byte[] signature);
}
