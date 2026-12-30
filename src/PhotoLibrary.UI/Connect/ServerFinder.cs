using System.Net;
using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Connect;

/// <summary>
/// Finds the member's own server again on the home Wi-Fi when it got a new address (task 4.9d, rules in <c>docs/tasks/4.9-find-the-server.md</c>,
/// section 6).
/// <para>
/// <b>When.</b> Only when the saved address does not answer, or another server answers there. Someone must be logged in, the server's key must be saved
/// and not changed, the saved address must be a plain http number address, and the phone must be on Wi-Fi without a VPN. The app must be on the screen, or
/// a running backup must be waiting for the server. A search starts at once when the server is first missed and at every
/// <see cref="ServerStatusWatch.FreshLook"/>, and then every <see cref="Pause"/>.
/// </para>
/// <para>
/// <b>What.</b> Every announcement goes through <see cref="AnnouncementRules"/>. What is left gets one question, the proof
/// (<see cref="ServerProofQuestion"/>), and nothing else. Only after a right proof comes <c>server/info</c>, still without a login. The new address is
/// saved when no second running copy of the library was seen, the phone is still on the same Wi-Fi, and the saved server is still the one the search
/// started with. The login, the name, the key and the backup list stay.
/// </para>
/// <para>
/// <b>A wrong key</b> never changes the address: it sets <see cref="SavedServer.KeyChanged"/>, and the searches end until the person types the address.
/// </para>
/// <para>
/// <b>A server that the phone uses only encrypted</b> (task 5.4d) is looked for at the encrypted port of the announcement (<c>tls</c>), and every
/// question goes over a connection that only the saved key can open. Nothing is asked over plain HTTP. Here the searches go on after a wrong key: a
/// stranger who shows one must not keep the phone from finding its real server.
/// </para>
/// </summary>
public sealed class ServerFinder : IDisposable
{
    /// <summary>From the start of one search to the start of the next, while the server stays off.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(60);

    public static readonly TimeSpan ListenLimit = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan SecondCopyWait = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan SearchLimit = TimeSpan.FromSeconds(20);
    public const int MaxAnnouncements = 20;
    public const int MaxCandidates = 5;

    private readonly ServerConnection _connection;
    private readonly ServerTrust _trust;
    private readonly ServerConnector _connector;
    private readonly AuthSession _session;
    private readonly ServerStatusWatch _watch;
    private readonly IServerDiscovery _discovery;
    private readonly ICurrentWifi _wifi;
    private readonly IWaitingBackup _backup;
    private readonly ServerProofQuestion _question;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly object _lock = new();

    private bool _missed; // the last answer was not "my server is here"
    private bool _atOnce = true; // the next search does not have to wait for the pause
    private bool _tellDifferentServer; // another server is at the saved address, and the person has not been told yet
    private bool _running;
    private long? _lastStart;
    private ITimer? _next;
    private CancellationTokenSource? _stop;
    private bool _disposed;

    /// <param name="log">Gets one line per search, with reasons and numbers only.</param>
    public ServerFinder(
        ServerConnection connection,
        ServerTrust trust,
        ServerConnector connector,
        AuthSession session,
        ServerStatusWatch watch,
        IServerDiscovery discovery,
        ICurrentWifi wifi,
        IWaitingBackup backup,
        ServerProofQuestion question,
        TimeProvider time,
        Action<string> log)
    {
        _connection = connection;
        _trust = trust;
        _connector = connector;
        _session = session;
        _watch = watch;
        _discovery = discovery;
        _wifi = wifi;
        _backup = backup;
        _question = question;
        _time = time;
        _log = log;

        trust.SearchFirst = OnDifferentServer;
        trust.Answered += OnAnswered;
        watch.FreshLook += OnFreshLook;
    }

    /// <summary>The search that runs now, or the last one (tests wait for it).</summary>
    public Task LastSearch { get; private set; } = Task.CompletedTask;

    public void Dispose()
    {
        _trust.Answered -= OnAnswered;
        _watch.FreshLook -= OnFreshLook;
        _trust.SearchFirst = null;
        lock (_lock)
        {
            _disposed = true;
            _next?.Dispose();
            _ = _stop?.CancelAsync();
        }
    }

    // ---------------------------------------------------------------- when

    private void OnFreshLook()
    {
        lock (_lock)
        {
            _atOnce = true;
        }
    }

    private void OnAnswered(TrustAnswer answer)
    {
        if (answer == TrustAnswer.Verified)
        {
            lock (_lock)
            {
                _missed = false;
                _atOnce = true; // the next time it is missed is a "first time" again
                _tellDifferentServer = false;
                _next?.Dispose();
                _next = null;
                _ = _stop?.CancelAsync(); // it is back at its old place
            }
        }
        else if (answer == TrustAnswer.CannotReach)
        {
            lock (_lock)
            {
                _missed = true;
                _tellDifferentServer = false; // nobody is there now: nothing to tell
            }

            TryStart();
        }
    }

    // ServerTrust asks: "another server is at the saved address: do you look for ours first?" It waits for the answer, so nothing slow here.
    private bool OnDifferentServer()
    {
        lock (_lock)
        {
            _missed = true;
            if (_running)
            {
                _tellDifferentServer = true;
                return true;
            }
        }

        return TryStart(tellDifferentServer: true);
    }

    /// <param name="tellDifferentServer">Another server is at the saved address: the person is told when the search found nothing.</param>
    /// <returns>True when a search started, or (for another server) when the next one is less than <see cref="Pause"/> away.</returns>
    private bool TryStart(bool tellDifferentServer = false)
    {
        // The cheap questions first, outside the lock: they go to other classes.
        if (_connection.Current is not { PublicKey: { } key } saved
            || (saved.KeyChanged && !saved.Encrypted)
            || !IsReplaceable(saved)
            || (!_watch.IsOnTheScreen && !_backup.IsWaitingForServer)
            || _wifi.Read() is not { } wifi)
        {
            return false;
        }

        lock (_lock)
        {
            if (_disposed || _running || !_missed)
            {
                return false;
            }

            if (!_atOnce && _lastStart is { } last && _time.GetElapsedTime(last) < Pause)
            {
                // Too early. The timer starts the next search; the message about another server waits for it ("search first").
                _tellDifferentServer |= tellDifferentServer;
                return tellDifferentServer;
            }

            _running = true;
            _atOnce = false;
            _tellDifferentServer |= tellDifferentServer;
            _lastStart = _time.GetTimestamp();
            _next?.Dispose();
            _next = _time.CreateTimer(_ => TryStart(), null, Pause, Timeout.InfiniteTimeSpan);
            _stop = new CancellationTokenSource(SearchLimit, _time);
            LastSearch = Task.Run(() => RunAsync(saved, Convert.FromBase64String(key), wifi, _stop));
            return true;
        }
    }

    /// <summary>
    /// Only a number address, and only plain http or our own encrypted connection: the member chose a name, or https with a certificate that Android
    /// checks, on purpose, and the app never puts anything weaker in its place.
    /// </summary>
    private static bool IsReplaceable(SavedServer saved) =>
        (saved.Encrypted || saved.Address.Scheme == Uri.UriSchemeHttp)
        && saved.Address.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6;

    private async Task RunAsync(SavedServer saved, byte[] key, WifiNetwork wifi, CancellationTokenSource stop)
    {
        var moved = false;
        try
        {
            if (await _session.IsLoggedInAsync(stop.Token))
            {
                moved = await new Search(this, saved, key, wifi).RunAsync(stop.Token);
            }
        }
        catch (OperationCanceledException)
        {
            _log("Server search: stopped");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _log($"Server search: failed ({exception.GetType().Name})"); // only the kind of error: its text could hold an address
        }

        await stop.CancelAsync(); // questions that are still on their way end too
        bool again, tell;
        lock (_lock)
        {
            _running = false;
            _stop = null;
            stop.Dispose();
            tell = _tellDifferentServer && !moved;
            _tellDifferentServer = false;
            again = _atOnce && _missed && !moved; // the Wi-Fi changed or the person tapped "Check now" while this search ran
        }

        if (moved)
        {
            // Ask the server at its new address now: "Server is on", and the pages load again by themselves.
            await _trust.CheckNowAsync(CancellationToken.None);
        }
        else if (tell && _connection.Current is { } current && current.IsSamePlace(saved))
        {
            _trust.TellDifferentServer(current.KeyChanged ? ServerKeyTexts.Whole : ConnectTexts.NotTheServerYouLoggedInTo(current.Address));
        }
        else if (again)
        {
            TryStart();
        }
    }

    // ---------------------------------------------------------------- one search

    private sealed class Search(ServerFinder finder, SavedServer saved, byte[] key, WifiNetwork wifi)
    {
        private readonly object _lock = new();
        private readonly Dictionary<Refusal, int> _refused = [];
        private readonly HashSet<IPEndPoint> _asked = [];
        private readonly HashSet<string> _startNumbers = []; // of every server that proved itself: two of them means two running copies
        private readonly List<Task> _questions = [];
        private readonly TaskCompletionSource _firstReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private IPEndPoint? _ready;
        private long _readyAt;

        /// <summary>True when the new address was saved.</summary>
        public async Task<bool> RunAsync(CancellationToken stop)
        {
            await ListenAsync(stop);
            await WaitForQuestionsAsync(stop);

            IPEndPoint? ready;
            int copies;
            bool wrongProof;
            lock (_lock)
            {
                ready = _ready;
                copies = _startNumbers.Count;
                wrongProof = _refused.ContainsKey(Refusal.WrongProof);
            }

            string result;
            var moved = false;
            if (copies > 1)
            {
                result = "two running copies, nothing changed"; // the phone cannot know which one is right
            }
            else if (ready is not null)
            {
                // The last look, just before the change. A stop (the server is back at its old address) also counts.
                stop.ThrowIfCancellationRequested();
                moved = wifi.Equals(finder._wifi.Read())
                    && await finder._connection.MoveAsync(saved, AddressOf(ready), CancellationToken.None);
                result = moved ? "found" : "found, but the network or the chosen server changed meanwhile";
            }
            else if (wrongProof && copies == 0)
            {
                if (!saved.KeyChanged)
                {
                    await finder._connection.SaveKeyStateAsync(saved, saved.PublicKey, keyChanged: true, CancellationToken.None);
                }

                result = "another key, nothing changed";
            }
            else
            {
                result = "not found";
            }

            finder._log($"Server search: {result}{RefusedText()}");
            return moved;
        }

        private Uri AddressOf(IPEndPoint endPoint) => new($"{(saved.Encrypted ? "https" : "http")}://{endPoint}/");

        private async Task ListenAsync(CancellationToken stop)
        {
            using var limit = new CancellationTokenSource(ListenLimit, finder._time);
            using var listening = CancellationTokenSource.CreateLinkedTokenSource(stop, limit.Token);
            var started = finder._time.GetTimestamp();
            _ = _firstReady.Task.ContinueWith(_ => StopSoon(limit, started), TaskScheduler.Default);

            var seen = 0;
            try
            {
                await foreach (var announcement in finder._discovery.ListenAsync(listening.Token).WithCancellation(listening.Token))
                {
                    if (++seen > MaxAnnouncements)
                    {
                        Refuse(Refusal.TooMany);
                        return; // a flood: this search listens no more
                    }

                    await LookAtAsync(announcement, stop, listening.Token);
                }
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
                // The time to listen is over.
            }
        }

        // A server proved itself: listen a little longer for a second running copy, then stop (and never longer than ListenLimit).
        private void StopSoon(CancellationTokenSource limit, long started)
        {
            if (ListenLimit - finder._time.GetElapsedTime(started) <= SecondCopyWait)
            {
                return;
            }

            try
            {
                limit.CancelAfter(SecondCopyWait);
            }
            catch (ObjectDisposedException)
            {
                // The listening ended by itself meanwhile.
            }
        }

        private async Task LookAtAsync(IFoundAnnouncement announcement, CancellationToken stop, CancellationToken listening)
        {
            if (!AnnouncementRules.IsPlausibleName(announcement.Name))
            {
                Refuse(Refusal.Broken);
                return;
            }

            AnnouncementDetails? details;
            using (var limit = new CancellationTokenSource(ReadLimit, finder._time))
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(listening, limit.Token))
            {
                try
                {
                    details = await announcement.ReadAsync(linked.Token).WaitAsync(linked.Token);
                }
                catch (OperationCanceledException) when (!listening.IsCancellationRequested)
                {
                    details = null; // too slow
                }
                catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
                {
                    details = null;
                }
            }

            var (refusal, endPoints) = AnnouncementRules.Judge(details, saved.ServerId, wifi);
            if (refusal != Refusal.None)
            {
                Refuse(refusal);
                return;
            }

            if (saved.Encrypted)
            {
                if (AnnouncementRules.ReadTlsPort(details!) is not { } port)
                {
                    Refuse(Refusal.NotEncrypted);
                    return;
                }

                endPoints = [.. endPoints.Select(endPoint => new IPEndPoint(endPoint.Address, port))];
            }

            foreach (var endPoint in endPoints)
            {
                lock (_lock)
                {
                    // The saved address did not answer just now: the normal "is it on?" question looks after it. An encrypted one is asked all the
                    // same: perhaps it did answer, with another key, and only this search can say so.
                    if ((!saved.Encrypted && AddressOf(endPoint) == saved.Address) || _asked.Contains(endPoint))
                    {
                        continue;
                    }

                    if (_asked.Count >= MaxCandidates)
                    {
                        Count(Refusal.TooMany);
                        return;
                    }

                    _asked.Add(endPoint);
                    _questions.Add(AskAsync(endPoint, stop)); // side by side: a slow stranger does not hold up the real server
                }
            }
        }

        private async Task AskAsync(IPEndPoint endPoint, CancellationToken stop)
        {
            await Task.Yield(); // not inside the caller's lock
            try
            {
                var proof = await finder._question.AskAsync(endPoint, saved.ServerId, key, stop, overTls: saved.Encrypted);
                if (proof.Refusal != Refusal.None)
                {
                    Refuse(proof.Refusal);
                    return;
                }

                lock (_lock)
                {
                    _startNumbers.Add(proof.StartNumber!);
                }

                // It is our server. Is it ready for use? (No login is sent for this question either.)
                var info = await finder._connector.ProbeAsync(AddressOf(endPoint), stop, ServerProofQuestion.AnswerLimit, saved.Pin);
                if (info is not { Succeeded: true, Info.ServerId: { } id } || id != saved.ServerId)
                {
                    Refuse(Refusal.NotReady);
                    return;
                }

                lock (_lock)
                {
                    if (_ready is null)
                    {
                        _ready = endPoint;
                        _readyAt = finder._time.GetTimestamp();
                    }
                }

                _firstReady.TrySetResult();
            }
            catch (OperationCanceledException)
            {
                // The whole search ended.
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Refuse(Refusal.NoProof);
            }
        }

        // The listening is over. Questions that are still on their way may end; once one server is ready, only a little longer.
        private async Task WaitForQuestionsAsync(CancellationToken stop)
        {
            Task all;
            lock (_lock)
            {
                all = Task.WhenAll(_questions);
            }

            await Task.WhenAny(all, _firstReady.Task).WaitAsync(stop);
            if (all.IsCompleted)
            {
                return;
            }

            TimeSpan left;
            lock (_lock)
            {
                left = SecondCopyWait - finder._time.GetElapsedTime(_readyAt);
            }

            if (left > TimeSpan.Zero)
            {
                await Task.WhenAny(all, Task.Delay(left, finder._time, stop));
            }
        }

        private void Refuse(Refusal reason)
        {
            lock (_lock)
            {
                Count(reason);
            }
        }

        private void Count(Refusal reason) => _refused[reason] = _refused.GetValueOrDefault(reason) + 1;

        private string RefusedText()
        {
            lock (_lock)
            {
                return _refused.Count == 0
                    ? ""
                    : $", {_refused.Values.Sum()} refused ({string.Join(", ", _refused.OrderBy(pair => pair.Key).Select(pair => $"{pair.Value} {Words(pair.Key)}"))})";
            }
        }

        private static string Words(Refusal reason) => reason switch
        {
            Refusal.Broken => "broken",
            Refusal.OtherServer => "other server",
            Refusal.WrongNetwork => "wrong network",
            Refusal.TooMany => "too many",
            Refusal.WrongProof => "wrong proof",
            Refusal.NotReady => "not ready",
            Refusal.NotEncrypted => "not encrypted",
            _ => "no proof",
        };
    }
}
