using System.Net;
using System.Net.Sockets;

namespace PhotoLibrary.Server.Devices;

/// <summary>Finds the IP addresses of a host name. Tests give a made-up one, so no test needs a real DNS server.</summary>
public interface IHostNameResolver
{
    /// <summary>The addresses of the name. Empty when the name is not known or the lookup took too long.</summary>
    Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken);
}

/// <summary>The real DNS lookup, with a short time limit: a slow name server must not hold up the "make a code" request.</summary>
public sealed class DnsHostNameResolver : IHostNameResolver
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Limit);
        try
        {
            return await Dns.GetHostAddressesAsync(host, limit.Token);
        }
        catch (SocketException)
        {
            return [];
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return []; // our own time limit, not the caller leaving
        }
    }
}
