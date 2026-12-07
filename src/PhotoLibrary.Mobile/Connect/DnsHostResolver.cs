using System.Net;
using System.Net.Sockets;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile.Connect;

/// <summary>
/// The phone's own name lookup (the normal DNS, which on most home networks also knows names like <c>laptop.local</c>).
/// It lives here and not in <c>PhotoLibrary.UI</c>, because <c>Dns</c> is not allowed in browser code.
/// </summary>
public sealed class DnsHostResolver : IHostResolver
{
    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        try
        {
            return await Dns.GetHostAddressesAsync(host, cancellationToken);
        }
        catch (SocketException)
        {
            return []; // the name is not known
        }
    }
}
