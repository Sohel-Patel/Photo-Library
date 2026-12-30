using System.Net.NetworkInformation;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Settings;

namespace PhotoLibrary.Server.Networking.Announcing;

public static class AnnouncingSetup
{
    /// <summary>
    /// The announcement on the home network (task 4.9c). NORMAL mode only: a server in setup mode or "library not found" mode never gets this
    /// service, so it cannot announce itself.
    /// </summary>
    public static IServiceCollection AddPhotoLibraryAnnouncing(this IServiceCollection services)
    {
        services.TryAddSingleton<Func<IReadOnlyList<HomeNetwork>>>(() => HomeNetworks.Read()); // tests give a pretend network
        services.TryAddSingleton<IMdnsLinkFactory, MdnsLinkFactory>();
        services.AddHostedService<ServerAnnouncementService>();
        return services;
    }
}

/// <summary>Runs the <see cref="ServerAnnouncer"/> while the server runs, once the setup is done.</summary>
internal sealed class ServerAnnouncementService(
    IOptions<PhotoLibraryOptions> options,
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    Func<IReadOnlyList<HomeNetwork>> readNetworks,
    IMdnsLinkFactory links,
    HttpsEndpoint https,
    TimeProvider time,
    ILogger<ServerAnnouncementService> logger) : BackgroundService
{
    /// <summary>How often it looks for a new address or a network that turned Public.</summary>
    internal static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan MostTimeForGoodbye = TimeSpan.FromSeconds(2);

    private int _addressChanged;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.AnnounceOnNetwork || !options.Value.ListenOnNetwork)
        {
            return;
        }

        NetworkAddressChangedEventHandler onChange = (_, _) => Interlocked.Exchange(ref _addressChanged, 1);
        ServerAnnouncer? announcer = null;
        try
        {
            await WaitUntilStartedAsync(stoppingToken); // not before phones can really connect
            NetworkChange.NetworkAddressChanged += onChange;
            while (true)
            {
                try
                {
                    announcer ??= await MakeAnnouncerAsync(stoppingToken);
                    if (announcer is not null)
                    {
                        await announcer.RefreshAsync(openAgain: Interlocked.Exchange(ref _addressChanged, 0) == 1, stoppingToken);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "The announcement on the home network had a problem. Everything else works");
                }

                await Task.Delay(LookEvery, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The server stops.
        }
        finally
        {
            NetworkChange.NetworkAddressChanged -= onChange;
            if (announcer is not null)
            {
                using var limit = new CancellationTokenSource(MostTimeForGoodbye);
                await announcer.StopAsync(limit.Token);
            }
        }
    }

    /// <summary>Null while no account exists yet: nobody can connect a phone before the setup is done.</summary>
    private async Task<ServerAnnouncer?> MakeAnnouncerAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        if (!await users.Users.AnyAsync(cancellationToken)
            || await scope.ServiceProvider.GetRequiredService<ServerSettingsService>().GetServerIdAsync(cancellationToken) is not { } serverId)
        {
            return null;
        }

        return new ServerAnnouncer(new ServerAnnouncement(serverId, options.Value.Port, https.Port), readNetworks, links, time, logger);
    }

    private async Task WaitUntilStartedAsync(CancellationToken cancellationToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await started.Task.WaitAsync(cancellationToken);
    }
}
