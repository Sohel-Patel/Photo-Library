using System.Net;
using System.Net.Sockets;
using Android.Content;
using Android.Net;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile.Connect;

/// <summary>
/// The Wi-Fi the phone uses NOW (task 4.9d): its IPv4 address there and the size of that network. Only the network that the app's requests really take
/// counts. A Wi-Fi that Android does not use (it prefers mobile data), or a VPN on top of it, gives null: then the app does not search.
/// </summary>
public sealed class AndroidCurrentWifi : ICurrentWifi
{
    public WifiNetwork? Read()
    {
        try
        {
            var connectivity = Android.App.Application.Context.GetSystemService(Context.ConnectivityService) as ConnectivityManager;
            if (connectivity?.ActiveNetwork is not { } network
                || connectivity.GetNetworkCapabilities(network) is not { } capabilities
                || !capabilities.HasTransport(TransportType.Wifi)
                || capabilities.HasTransport(TransportType.Vpn)
                || !capabilities.HasCapability(NetCapability.NotVpn))
            {
                return null;
            }

            foreach (var link in connectivity.GetLinkProperties(network)?.LinkAddresses ?? [])
            {
                if (link.Address?.GetAddress() is { Length: 4 } bytes)
                {
                    return new WifiNetwork(new IPAddress(bytes), link.PrefixLength, network.NetworkHandle);
                }
            }

            return null; // an IPv6-only network
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null; // not clear: no search
        }
    }
}
