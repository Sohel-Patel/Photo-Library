using System.Net;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Android.Content;
using Android.Net.Nsd;
using Android.Net.Wifi;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile.Connect;

/// <summary>
/// Hears the servers' announcements on the home Wi-Fi with Android's own service, <c>NsdManager</c> (task 4.9d). It only listens and reads:
/// <see cref="ServerFinder"/> checks everything it gives.
/// <para>
/// Some phones drop these packets to save battery unless an app holds a <c>MulticastLock</c>. The app holds it only while it listens, and always lets it
/// go, also after an error.
/// </para>
/// </summary>
public sealed class AndroidServerDiscovery : IServerDiscovery
{
    private const string ServiceType = "_photolibrary._tcp";

    // More than the finder looks at in one search; what comes on top is dropped here (a flood cannot fill the memory).
    private const int MaxWaiting = 64;

    public async IAsyncEnumerable<IFoundAnnouncement> ListenAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var context = Android.App.Application.Context;
        if (context.GetSystemService(Context.NsdService) is not NsdManager nsd)
        {
            yield break;
        }

        var found = Channel.CreateBounded<IFoundAnnouncement>(new BoundedChannelOptions(MaxWaiting) { FullMode = BoundedChannelFullMode.DropWrite });
        using var listener = new DiscoveryListener(nsd, found.Writer);
        var multicast = (context.GetSystemService(Context.WifiService) as WifiManager)?.CreateMulticastLock("PhotoLibrary:find-server");
        var listening = false;
        try
        {
            multicast?.SetReferenceCounted(false);
            multicast?.Acquire();
            nsd.DiscoverServices(ServiceType, NsdProtocol.DnsSd, listener);
            listening = true;

            await foreach (var announcement in found.Reader.ReadAllAsync(cancellationToken))
            {
                yield return announcement;
            }
        }
        finally
        {
            if (listening)
            {
                Quietly(() => nsd.StopServiceDiscovery(listener));
                await listener.Ended.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            Quietly(() =>
            {
                if (multicast?.IsHeld == true)
                {
                    multicast.Release();
                }
            });
        }
    }

    // Android throws for "you never started that" and "already stopped". Neither matters at the end of a search.
    private static void Quietly(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Android.Util.Log.Warn("PhotoLibrary", $"Server search: could not stop listening ({exception.GetType().Name})");
        }
    }

    private sealed class DiscoveryListener(NsdManager nsd, ChannelWriter<IFoundAnnouncement> found) : Java.Lang.Object, NsdManager.IDiscoveryListener
    {
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completed when Android said that the listening stopped (or never started).</summary>
        public Task Ended => _ended.Task;

        public void OnServiceFound(NsdServiceInfo? serviceInfo)
        {
            if (serviceInfo is not null)
            {
                found.TryWrite(new FoundService(nsd, serviceInfo));
            }
        }

        public void OnServiceLost(NsdServiceInfo? serviceInfo)
        {
        }

        public void OnDiscoveryStarted(string? serviceType)
        {
        }

        public void OnDiscoveryStopped(string? serviceType) => _ended.TrySetResult();

        public void OnStartDiscoveryFailed(string? serviceType, NsdFailure errorCode)
        {
            found.TryComplete();
            _ended.TrySetResult();
        }

        public void OnStopDiscoveryFailed(string? serviceType, NsdFailure errorCode) => _ended.TrySetResult();
    }

    private sealed class FoundService(NsdManager nsd, NsdServiceInfo service) : IFoundAnnouncement
    {
        public string? Name => service.ServiceName;

        public async Task<AnnouncementDetails?> ReadAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                var listener = new ResolveListener();
#pragma warning disable CA1422 // Android 14 has a newer way; this one works on every version from Android 10
                nsd.ResolveService(service, listener);
#pragma warning restore CA1422
                var (info, failure) = await listener.Answer.WaitAsync(cancellationToken);
                if (info is not null)
                {
                    return Read(info);
                }

                if (failure != NsdFailure.AlreadyActive)
                {
                    return null;
                }

                // Older Android reads one announcement at a time, and an earlier one (too slow for us) is still being read.
                await Task.Delay(100, cancellationToken);
            }
        }

        private static AnnouncementDetails Read(NsdServiceInfo info)
        {
#pragma warning disable CA1422 // the list of all addresses needs Android 14; one is enough
            var address = info.Host?.GetAddress();
#pragma warning restore CA1422
            var text = (info.Attributes ?? new Dictionary<string, byte[]>())
                .Select(entry => new KeyValuePair<string, byte[]?>(entry.Key, entry.Value))
                .ToList();
            return new AnnouncementDetails(address is null ? [] : [new IPAddress(address)], info.Port, text);
        }
    }

    private sealed class ResolveListener : Java.Lang.Object, NsdManager.IResolveListener
    {
        private readonly TaskCompletionSource<(NsdServiceInfo? Info, NsdFailure Failure)> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<(NsdServiceInfo? Info, NsdFailure Failure)> Answer => _answer.Task;

        public void OnServiceResolved(NsdServiceInfo? serviceInfo) => _answer.TrySetResult((serviceInfo, default));

        public void OnResolveFailed(NsdServiceInfo? serviceInfo, NsdFailure errorCode) => _answer.TrySetResult((null, errorCode));
    }
}
