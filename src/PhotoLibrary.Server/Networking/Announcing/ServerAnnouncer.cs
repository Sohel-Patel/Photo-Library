using System.Net;

namespace PhotoLibrary.Server.Networking.Announcing;

/// <summary>
/// Keeps the announcement right on every home network (task 4.9c): says hello on a new one, goodbye on one that is gone, turned Public or when
/// the server stops, and answers questions in between. <see cref="RefreshAsync"/> is called every few seconds.
/// Nothing here may ever stop the server: a problem is one warning line, and it tries again.
/// </summary>
public sealed class ServerAnnouncer(
    ServerAnnouncement announcement,
    Func<IReadOnlyList<HomeNetwork>> readNetworks,
    IMdnsLinkFactory links,
    TimeProvider time,
    ILogger logger) : IAsyncDisposable
{
    /// <summary>One answer to everybody per second is enough (everybody hears it); a flood of questions gets no flood of answers.</summary>
    private static readonly TimeSpan BetweenAnswersToEverybody = TimeSpan.FromSeconds(1);

    private const int MaxAnswersToOneSenderPerSecond = 20;

    private readonly Dictionary<HomeNetwork, OpenNetwork> _open = [];
    private bool _problemLogged;

    /// <summary>Compares the networks with the last time and announces or takes back what changed.</summary>
    /// <param name="openAgain">Close and open every network again: an address of this computer changed, so Windows may have forgotten our sockets.</param>
    public async Task RefreshAsync(bool openAgain, CancellationToken cancellationToken)
    {
        Exception? problem = null;
        IReadOnlyList<HomeNetwork> wanted = [];
        try
        {
            wanted = readNetworks();
        }
        catch (Exception ex) // Windows could not say which networks are private: then none is
        {
            problem = ex;
        }

        // First the old ones: a goodbye after the new hello would make the phones forget the server.
        foreach (var (network, open) in _open.ToList())
        {
            if (!wanted.Contains(network))
            {
                await SayGoodbyeAsync(network, open, cancellationToken);
                await CloseAsync(network, open);
                logger.LogInformation("The server is no longer announced at {Address}", network.Address);
            }
            else if (openAgain || open.Link.IsBroken)
            {
                await CloseAsync(network, open);
            }
        }

        foreach (var network in wanted)
        {
            try
            {
                if (_open.TryGetValue(network, out var open))
                {
                    if (!open.SaidTwice)
                    {
                        open.SaidTwice = true; // Wi-Fi may lose a packet, so the hello is said twice
                        await open.Link.SendAsync(announcement.Hello(network.Address), null, cancellationToken);
                    }

                    continue;
                }

                await OpenAsync(network, cancellationToken);
                logger.LogInformation("The server is announced on the home network at {Address}, so phones can find it", network.Address);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                problem = ex;
            }
        }

        if (problem is not null && !_problemLogged)
        {
            logger.LogWarning(problem, "The server cannot announce itself on the home network now. Everything else works. It tries again by itself");
        }

        _problemLogged = problem is not null;
    }

    /// <summary>Goodbye on every network, then everything is closed.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await Task.WhenAll(_open.ToList().Select(entry => SayGoodbyeAsync(entry.Key, entry.Value, cancellationToken)));
        foreach (var (network, open) in _open.ToList())
        {
            await CloseAsync(network, open);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var (network, open) in _open.ToList())
        {
            await CloseAsync(network, open);
        }
    }

    private async Task OpenAsync(HomeNetwork network, CancellationToken cancellationToken)
    {
        var open = new OpenNetwork();
        open.Link = links.Open(network, (packet, sender) => AnswerAsync(network, open, packet, sender));
        try
        {
            await open.Link.SendAsync(announcement.Hello(network.Address), null, cancellationToken);
            _open[network] = open;
        }
        catch
        {
            await open.Link.DisposeAsync();
            throw;
        }
    }

    private async Task AnswerAsync(HomeNetwork network, OpenNetwork open, byte[] packet, IPEndPoint sender)
    {
        try
        {
            if (announcement.Answer(packet, sender, network) is { } answer && open.MayAnswer(answer.OnlyToSender, time) && open.Link is { } link)
            {
                await link.SendAsync(answer.Packet, answer.OnlyToSender ? sender : null, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "An answer on the home network could not be sent");
        }
    }

    private async Task SayGoodbyeAsync(HomeNetwork network, OpenNetwork open, CancellationToken cancellationToken)
    {
        try
        {
            var goodbye = announcement.Goodbye(network.Address);
            await open.Link.SendAsync(goodbye, null, cancellationToken);
            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken); // twice: Wi-Fi may lose a packet
            await open.Link.SendAsync(goodbye, null, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "The goodbye could not be sent at {Address} (the network is gone)", network.Address);
        }
    }

    private async Task CloseAsync(HomeNetwork network, OpenNetwork open)
    {
        _open.Remove(network);
        await open.Link.DisposeAsync();
    }

    private sealed class OpenNetwork
    {
        private readonly Lock _gate = new();
        private long? _lastToEverybody;
        private long _secondStarted;
        private int _answersThisSecond;

        public IMdnsLink Link { get; set; } = null!;

        public bool SaidTwice { get; set; }

        public bool MayAnswer(bool onlyToSender, TimeProvider time)
        {
            lock (_gate)
            {
                var now = time.GetTimestamp();
                if (!onlyToSender)
                {
                    if (_lastToEverybody is { } last && time.GetElapsedTime(last, now) < BetweenAnswersToEverybody)
                    {
                        return false;
                    }

                    _lastToEverybody = now;
                    return true;
                }

                if (_answersThisSecond == 0 || time.GetElapsedTime(_secondStarted, now) >= TimeSpan.FromSeconds(1))
                {
                    _secondStarted = now;
                    _answersThisSecond = 0;
                }

                return ++_answersThisSecond <= MaxAnswersToOneSenderPerSecond;
            }
        }
    }
}
