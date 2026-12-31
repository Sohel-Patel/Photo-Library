namespace PhotoLibrary.UI.Connect;

/// <summary>What <see cref="ServerTrust.VerifyAsync"/> found out about the server at the saved address.</summary>
public enum TrustAnswer
{
    /// <summary>The server at the address says it is the saved one (same <c>ServerId</c>).</summary>
    Verified,

    /// <summary>Nobody answered. Nothing is known, so nothing may be sent.</summary>
    CannotReach,

    /// <summary>Something answered, but it is NOT the server the person logged in to (another id, or not a PhotoLibrary server).</summary>
    DifferentServer,
}

/// <summary>Another server answers at the saved address. Nothing (no token, no password) was sent to it.</summary>
public sealed class DifferentServerException(Uri address) : HttpRequestException(ConnectTexts.NotTheServerYouLoggedInTo(address));

/// <summary>
/// "Is the server at the saved address still MY server?" A café Wi-Fi can hand out the same IP address that the home network
/// has, so an address alone proves nothing. The server's id (<c>ServerId</c> in <c>server/info</c>) does.
/// <list type="bullet">
/// <item>Before the first request that carries anything private (a password, an access token, a refresh token) the app asks
/// <c>server/info</c> (with no token) and compares the id. A different id: nothing is sent, ever, and
/// <see cref="DifferentServerFound"/> is raised.</item>
/// <item>One yes is kept ("verified") until the picture can have changed: a request failed (server unreachable), the network
/// changed or the app came back to the screen (the app calls <see cref="Reset"/>), or another server was chosen.
/// Then the next request asks again.</item>
/// <item>Many requests at the same moment share one question. If the network changes while the question is on its way, the
/// answer is not trusted and the question is asked again.</item>
/// </list>
/// Task 3.4 (online / offline): <see cref="CheckNowAsync"/> asks again on purpose (the regular "is it on?" check),
/// <see cref="Answered"/> lets the status watch hear every answer, and <see cref="RequestFailed"/> tells it that a real
/// request did not get through.
/// </summary>
public sealed class ServerTrust
{
    /// <summary>
    /// How long the server may take to answer "who are you?". Shorter than the Connect screen's
    /// <see cref="ServerConnector.Timeout"/>: this question is asked all the time, and a silent server (a laptop that is
    /// switched off) must not keep the app waiting.
    /// </summary>
    public static readonly TimeSpan QuestionTimeout = TimeSpan.FromSeconds(3);

    private const int MaxTries = 3;

    private readonly ServerConnection _connection;
    private readonly ServerConnector _connector;
    private readonly object _lock = new();
    private int _generation; // goes up with every Reset
    private bool _verified;
    private (int Generation, Task<TrustAnswer> Question)? _asking;

    public ServerTrust(ServerConnection connection, ServerConnector connector)
    {
        _connection = connection;
        _connector = connector;
        connection.Changed += Reset; // another server or address: the old yes means nothing
    }

    /// <summary>True while the last question was answered "same server" and nothing has happened since.</summary>
    public bool IsVerified
    {
        get
        {
            lock (_lock)
            {
                return _verified;
            }
        }
    }

    /// <summary>The encrypted port that the saved server named with its last yes (task 5.4d), or null.</summary>
    public int? EncryptedPort { get; private set; }

    /// <summary>
    /// The server at the saved plain address said with its last yes that it accepts only encrypted connections (from version 0.6). Nothing
    /// private is sent there (<see cref="ServerIdentityHandler"/>): the app moves to the encrypted address first.
    /// </summary>
    public bool PlainRefused { get; private set; }

    /// <summary>Set by <see cref="EncryptionMove"/>: tries the move now and ends when that try is over.</summary>
    public Func<Task>? MoveNow { get; set; }

    /// <summary>Raised when another server answered; the text is the message for the person.</summary>
    public event Action<string>? DifferentServerFound;

    /// <summary>
    /// Set by <see cref="ServerFinder"/> (task 4.9d, owner's decision Q4): asked when another server answers at the saved address. True means "I
    /// look for our own server first": <see cref="DifferentServerFound"/> is then not raised now, but by <see cref="TellDifferentServer"/> when the
    /// search found nothing. It must answer at once (the first question of the app waits for it).
    /// </summary>
    public Func<bool>? SearchFirst { get; set; }

    /// <summary>True while another server answers at the saved address and the app looks for its own server before it tells the person.</summary>
    public bool IsSearchingFirst { get; private set; }

    /// <summary>The search for our own server found nothing: tell the person about the other server now.</summary>
    public void TellDifferentServer(string message)
    {
        IsSearchingFirst = false;
        DifferentServerFound?.Invoke(message);
    }


    /// <summary>
    /// Raised after every real question to the server (app start, after a failed request, a network change, the app back on
    /// the screen, the status watch's own checks), with what the server said. Not raised when nothing was asked (no server
    /// chosen) or when the picture changed while the question was on its way (that answer is thrown away and asked again).
    /// </summary>
    public event Action<TrustAnswer>? Answered;

    /// <summary>
    /// Raised when a real request did not get through (see <see cref="NoteRequestFailed"/>). The status watch asks at once
    /// whether the server is still on, instead of waiting for its next regular check.
    /// </summary>
    public event Action? RequestFailed;

    /// <summary>The picture may have changed (network change, app back on the screen, a failed request): ask again before the next request.</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _verified = false;
            _generation++;
        }
    }

    /// <summary>
    /// A real request failed because the server could not be reached: forget the yes (<see cref="Reset"/>) and tell the
    /// listeners (<see cref="RequestFailed"/>).
    /// </summary>
    public void NoteRequestFailed()
    {
        Reset();
        RequestFailed?.Invoke();
    }

    /// <summary>
    /// Asks the server who it is again, even when the last answer was "yes" (nothing has happened to the network, the app
    /// only wants to know that the server is still there). Unlike <see cref="Reset"/> it does NOT make requests that are on
    /// their way ask again: they share this question. Sends no token.
    /// </summary>
    public Task<TrustAnswer> CheckNowAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _verified = false;
        }

        return VerifyAsync(cancellationToken);
    }

    /// <summary>Asks the server who it is, unless the last answer still counts. Sends no token.</summary>
    public async Task<TrustAnswer> VerifyAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < MaxTries; attempt++)
        {
            Task<TrustAnswer> question;
            TaskCompletionSource<TrustAnswer>? mine = null;
            int generation;
            lock (_lock)
            {
                if (_verified)
                {
                    return TrustAnswer.Verified;
                }

                generation = _generation;
                if (_asking is not { } asking || asking.Generation != generation)
                {
                    mine = new TaskCompletionSource<TrustAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
                    asking = (generation, mine.Task);
                    _asking = asking;
                }

                question = asking.Question;
            }

            if (mine is not null)
            {
                // Started outside the lock (an event handler may call back into this class). The question has its own time
                // limit (QuestionTimeout) and is not tied to this caller's token: other callers share the answer.
                _ = RunQuestionAsync(generation, mine);
            }

            var answer = await question.WaitAsync(cancellationToken);
            lock (_lock)
            {
                if (generation == _generation)
                {
                    return answer; // nothing changed while we asked
                }
            }

            // The network changed while the question was on its way: that answer may be about the old network.
        }

        return TrustAnswer.CannotReach;
    }

    /// <summary>Like <see cref="VerifyAsync"/>, but throws when the answer is not "same server": the request must not be sent.</summary>
    /// <exception cref="DifferentServerException">Another server answered.</exception>
    /// <exception cref="HttpRequestException">Nobody answered.</exception>
    public async Task EnsureVerifiedAsync(CancellationToken cancellationToken)
    {
        var saved = _connection.Current ?? throw new HttpRequestException("No server has been chosen yet.");
        switch (await VerifyAsync(cancellationToken))
        {
            case TrustAnswer.DifferentServer:
                throw new DifferentServerException(saved.Address);
            case TrustAnswer.CannotReach:
                throw new HttpRequestException(ConnectTexts.CannotReach(saved.Address));
        }
    }

    private async Task RunQuestionAsync(int generation, TaskCompletionSource<TrustAnswer> result)
    {
        try
        {
            result.SetResult(await AskAsync(generation));
        }
        catch (Exception exception)
        {
            result.SetException(exception);
        }
        finally
        {
            lock (_lock)
            {
                // The question is over: the next caller asks again unless the answer was "verified".
                if (_asking is { } asking && asking.Question == result.Task)
                {
                    _asking = null;
                }
            }
        }
    }

    private async Task<TrustAnswer> AskAsync(int generation)
    {
        var saved = _connection.Current;
        if (saved is null)
        {
            return TrustAnswer.CannotReach;
        }

        var result = await _connector.ProbeAsync(saved.Address, CancellationToken.None, QuestionTimeout, saved.Pin);
        var answer = result switch
        {
            { Succeeded: true, Info.ServerId: { } id } when id == saved.ServerId => TrustAnswer.Verified,
            { Problem: ConnectProblem.CannotReach or ConnectProblem.PlainHttpOnInternet } => TrustAnswer.CannotReach,
            _ => TrustAnswer.DifferentServer,
        };

        bool stillCurrent;
        lock (_lock)
        {
            stillCurrent = generation == _generation;
            if (answer == TrustAnswer.Verified && stillCurrent)
            {
                _verified = true;
                EncryptedPort = result.Info!.HttpsPort;
                PlainRefused = result.Info.HttpsOnly && saved.Address.Scheme == Uri.UriSchemeHttp && !_connector.MayStayPlain(saved.Address);
            }
        }

        if (answer == TrustAnswer.DifferentServer && SearchFirst?.Invoke() == true)
        {
            IsSearchingFirst = true;
        }
        else
        {
            IsSearchingFirst = false;
            if (answer == TrustAnswer.DifferentServer)
            {
                DifferentServerFound?.Invoke(ConnectTexts.NotTheServerYouLoggedInTo(saved.Address));
            }
        }

        if (stillCurrent)
        {
            Answered?.Invoke(answer);
        }

        return answer;
    }
}
