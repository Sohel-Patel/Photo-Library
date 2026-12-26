using System.Buffers.Binary;
using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PhotoLibrary.Contracts.Server;

/// <summary>Body of <c>POST /api/v1/server/prove</c> (no login): "prove that you are the server I know".</summary>
public sealed class ServerProofRequest
{
    /// <summary>New random bytes (<see cref="ServerProof.RandomBytes"/>), used for this one question only.</summary>
    [Required, MinLength(ServerProof.RandomBytes), MaxLength(ServerProof.RandomBytes)]
    public byte[] Random { get; init; } = [];
}

/// <summary>Answer of <c>POST /api/v1/server/prove</c>.</summary>
/// <param name="Signature">The server's signature over <see cref="ServerProof.BuildMessage"/> (ECDSA P-256, SHA-256, 64 bytes: r then s).</param>
/// <param name="StartNumber">A random number the server made when it started: it tells two running copies of one library apart.</param>
public sealed record ServerProofResponse(byte[] Signature, byte[] StartNumber);

/// <summary>Answer of <c>GET /api/v1/server/key</c> (members only).</summary>
/// <param name="PublicKey">The public half of the server's key (SubjectPublicKeyInfo, DER). It can check a proof, never make one.</param>
public sealed record ServerKeyResponse(byte[] PublicKey);

/// <summary>
/// The exact bytes that the server signs to prove who it is (task 4.9, <c>docs/tasks/4.9-find-the-server.md</c>, section 3).
/// The server and the phone app both use this one method, so they can never disagree about the layout.
/// </summary>
public static class ServerProof
{
    /// <summary>The length of the phone's random number.</summary>
    public const int RandomBytes = 32;

    /// <summary>The length of the server's start number.</summary>
    public const int StartNumberBytes = 16;

    /// <summary>The first field: a signature made for something else can never be used as a proof.</summary>
    public const string Purpose = "PhotoLibrary-server-proof";

    /// <summary>
    /// Every field is written with its length in front (4 bytes), so the bytes can be read in only one way.
    /// </summary>
    /// <param name="random">The phone's random number: an old answer does not fit a new question.</param>
    /// <param name="serverId">Which server.</param>
    /// <param name="address">The server's own address on this connection. A fake that passes the question on gets a proof for the REAL address.</param>
    /// <param name="port">The server's port on this connection.</param>
    /// <param name="startNumber">The server's start number.</param>
    public static byte[] BuildMessage(byte[] random, Guid serverId, IPAddress address, int port, byte[] startNumber)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(random.Length, RandomBytes);
        ArgumentOutOfRangeException.ThrowIfNotEqual(startNumber.Length, StartNumberBytes);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, IPEndPoint.MinPort);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, IPEndPoint.MaxPort);

        var portBytes = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(portBytes, (ushort)port);

        var message = new MemoryStream();
        AddField(message, Encoding.ASCII.GetBytes(Purpose));
        AddField(message, random);
        AddField(message, serverId.ToByteArray(bigEndian: true));
        AddField(message, AddressBytes(address));
        AddField(message, portBytes);
        AddField(message, startNumber);
        return message.ToArray();
    }

    // A server that listens on IPv6 and IPv4 together sees "::ffff:192.168.1.5" where the phone called "192.168.1.5": the same address.
    private static byte[] AddressBytes(IPAddress address) =>
        (address.AddressFamily == AddressFamily.InterNetworkV6 && address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).GetAddressBytes();

    private static void AddField(MemoryStream message, byte[] value)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, value.Length);
        message.Write(length);
        message.Write(value);
    }
}
