using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Core.Configuration;

namespace PhotoLibrary.Server.Networking;

/// <summary>
/// Where a phone on the home network opens the server (the same addresses the start-up log shows).
/// The adapters come from a function, so tests can give a fake network.
/// </summary>
public sealed class PhoneAddressService(
    IOptions<PhotoLibraryOptions> options,
    Func<IReadOnlyList<NetworkAdapterInfo>> readAdapters)
{
    public PhoneAddressesResponse Get()
    {
        var settings = options.Value;

        // ListenOnNetwork=false: the server answers on this computer only, so no address would work on a phone.
        IReadOnlyList<string> addresses = settings.ListenOnNetwork
            ? PhoneAddresses.Find(readAdapters(), settings.Port)
            : [];
        return new PhoneAddressesResponse(addresses, settings.ListenOnNetwork, settings.Port);
    }
}

public static class NetworkingSetup
{
    /// <summary>The real network adapters (tests replace them with a fake network) and the phone address service.</summary>
    public static IServiceCollection AddPhotoLibraryNetworking(this IServiceCollection services)
    {
        services.TryAddSingleton<Func<IReadOnlyList<NetworkAdapterInfo>>>(() => PhoneAddresses.ReadAdapters());
        services.AddSingleton<PhoneAddressService>();
        return services;
    }
}
