using System.Net;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Networking;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Server.Networking;

namespace PhotoLibrary.Server.Devices;

/// <summary>The addresses for a pairing QR code, or the reason why there are none.</summary>
public sealed record PairingAddressChoice(IReadOnlyList<string> Addresses, string? NoAddressReason);

/// <summary>
/// Decides which addresses go into a pairing QR code (decision Q4 in docs/tasks/3.5-qr-pairing.md), in this order:
/// <list type="number">
/// <item>The address the web page was opened with, but only if a phone could really use it: <c>https</c> to any name or
/// address, or plain <c>http</c> to a home-network address (the SAME rule the app uses, <see cref="HomeAddressRules"/>).
/// NEVER <c>localhost</c>, a loopback address, 0.0.0.0, or a name that points to one: they only reach the computer itself.</item>
/// <item>The setting <c>PairingAddresses</c> if the owner set it (it may hold a loopback address: only the owner can write
/// it), else the home-network addresses the server finds on its own network adapters.</item>
/// </list>
/// No duplicates, at most <see cref="MaxAddresses"/>. The app checks every address again before it sends anything.
/// </summary>
public sealed class PairingAddressPicker(
    IOptions<PhotoLibraryOptions> options,
    PhoneAddressService phoneAddresses,
    IHostNameResolver resolver)
{
    public const int MaxAddresses = 4;

    /// <param name="scheme">The scheme of the request that asks for the code ("http" or "https").</param>
    /// <param name="host">The Host header of that request, with its port: what the web page was opened with.</param>
    public async Task<PairingAddressChoice> PickAsync(string scheme, HostString host, CancellationToken cancellationToken)
    {
        var addresses = new List<string>();

        if (host.HasValue
            && PairingAddress.TryNormalize($"{scheme}://{host}", out var browserAddress)
            && await PhoneCanUseAsync(browserAddress, cancellationToken))
        {
            addresses.Add(browserAddress);
        }

        var settings = options.Value;
        var configured = settings.PairingAddresses
            .Select(text => PairingAddress.TryNormalize(text, out var normal) ? normal : null)
            .OfType<string>()
            .ToList();
        addresses.AddRange(configured.Count > 0 ? configured : phoneAddresses.Get().Addresses);

        var result = addresses.Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxAddresses).ToList();
        return result.Count > 0
            ? new PairingAddressChoice(result, null)
            : new PairingAddressChoice([], NoAddressReason(settings.ListenOnNetwork));
    }

    private static string NoAddressReason(bool listenOnNetwork) =>
        listenOnNetwork
            ? "A phone cannot reach this server yet: no home network was found, and this page was opened with an address "
              + "that only works on this computer. Open this page with the computer's network address, or set PairingAddresses."
            : "This server only listens on this computer (the setting ListenOnNetwork is off), so a phone cannot reach it. "
              + "Turn ListenOnNetwork on, or set PairingAddresses to an https address.";

    /// <summary>The rule for the address the page was opened with: usable from a phone, never only from this computer.</summary>
    private async Task<bool> PhoneCanUseAsync(string address, CancellationToken cancellationToken)
    {
        var uri = new Uri(address);
        var host = uri.DnsSafeHost;
        var plainHttp = uri.Scheme == Uri.UriSchemeHttp;

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        IReadOnlyList<IPAddress> addresses;
        if (IPAddress.TryParse(host, out var literal))
        {
            addresses = [literal];
        }
        else
        {
            addresses = await resolver.ResolveAsync(host, cancellationToken);
            if (addresses.Count == 0)
            {
                return !plainHttp; // an https name we cannot look up here may still work from the phone (a proxy); plain http cannot be judged
            }
        }

        if (addresses.Any(a => HomeAddressRules.IsLoopbackAddress(a) || a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any)))
        {
            return false;
        }

        // Plain http: every address behind the name must be a home-network address (one outside is enough to refuse).
        return !plainHttp || addresses.All(HomeAddressRules.IsHomeAddress);
    }
}
