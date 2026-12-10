using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Connect;

/// <summary>Where the app goes after a scan.</summary>
public enum PairingOutcome
{
    /// <summary>The phone is logged in. Go to Photos.</summary>
    Paired,

    /// <summary>The person is logged in already: ask <see cref="PairingResult.Question"/>, then call <see cref="PhonePairing.PairAsync"/> again with <c>confirmed: true</c> (or do nothing on Cancel). Nothing was changed.</summary>
    NeedsConfirmation,

    /// <summary>Stay on the Connect screen and show the message. The code is not used up (or never reached the server).</summary>
    ShowOnConnect,

    /// <summary>The server was saved but the code did not work (used, expired, not valid): go to Login and show the message. The password still works.</summary>
    GoToLogin,
}

/// <summary>Which question the screen must ask before a pairing goes on.</summary>
public enum PairingQuestion
{
    None,

    /// <summary>Logged in to the same server: "Log in with this code instead?" (<see cref="PairingTexts.SameServerQuestion"/>).</summary>
    SameServer,

    /// <summary>Logged in to another server: the usual "Connect to a different server?" question (<see cref="PairingResult.ServerName"/> is the new server).</summary>
    OtherServer,
}

/// <summary>What <see cref="PhonePairing.PairAsync"/> found. Never holds the code.</summary>
public sealed record PairingResult(
    PairingOutcome Outcome, string? Message, PairingQuestion Question = PairingQuestion.None, string? ServerName = null, string? UserName = null);

/// <summary>
/// The whole flow after a QR code was scanned, in plain C# (the camera and the screen come later, in task 3.5d). The order is
/// the safety of the code:
/// <list type="number">
/// <item>read the text (<see cref="PairingLink.Parse"/>): not a pairing code, nothing else happens;</item>
/// <item>for each address in the code, in order: the home-network rule (plain http only to the home network), then ask
/// <c>server/info</c> (no token, no code, 3 s). The first server that says it has the code's <c>ServerId</c> is the one. If
/// none does, nothing is sent: "belongs to another server", "cannot reach" or the home-network message;</item>
/// <item>the person is logged in already: ask first (nothing is changed until the answer);</item>
/// <item>save the server (<see cref="ServerSwitcher"/>: the same server at a new address keeps its place, another server logs
/// the old one out), then <see cref="AuthSession.PairAsync"/> sends the code through the guarded chain, which checks the id
/// AGAIN before the request leaves;</item>
/// <item>the answer: logged in; or a refused code (Login, with the server's words); or "too many tries" (a calm message, the
/// code is not bad); or a network problem.</item>
/// </list>
/// The code is never saved: it exists only in the text of the scan, in <see cref="PairingLink"/> and in the one request.
/// </summary>
public sealed class PhonePairing(
    ServerConnection connection, ServerConnector connector, HomeNetwork home, ServerSwitcher switcher, AuthSession session)
{
    /// <param name="scanned">The text of the QR code (from the camera scanner).</param>
    /// <param name="deviceName">The phone's own name, shown in the person's device list.</param>
    /// <param name="confirmed">True after the person answered yes to the question of an earlier <see cref="PairingOutcome.NeedsConfirmation"/>. Everything is checked again.</param>
    public async Task<PairingResult> PairAsync(string? scanned, string deviceName, bool confirmed, CancellationToken cancellationToken)
    {
        var parsed = PairingLink.Parse(scanned);
        if (parsed.Link is not { } link)
        {
            return OnConnect(parsed.Error!);
        }

        var search = await FindServerAsync(link, cancellationToken);
        if (search.Found is not { } found)
        {
            return OnConnect(search.Problem!);
        }

        var old = connection.Current;
        var isSameServer = old is not null && old.ServerId == link.ServerId;
        var loggedIn = old is not null && await session.IsLoggedInAsync(cancellationToken);
        if (loggedIn && !confirmed)
        {
            return isSameServer
                ? new PairingResult(PairingOutcome.NeedsConfirmation, PairingTexts.SameServerQuestion, PairingQuestion.SameServer)
                : new PairingResult(PairingOutcome.NeedsConfirmation, null, PairingQuestion.OtherServer, found.Info?.ServerName ?? found.Address?.Authority);
        }

        // From here on the person agreed (or nobody is logged in). The server is saved first: the guarded chain sends only to
        // the saved server, and it asks that server who it is before the code leaves the phone.
        var chosen = await switcher.ChooseAsync(found, cancellationToken);
        if (chosen == ChooseOutcome.NeedsLogoutFirst)
        {
            // Another server: the person was told they will be logged out of the old one, and the guarded chain can only talk to
            // the saved server, so the old server must go first.
            await switcher.SwitchAsync(found, cancellationToken);
        }

        // The same server and logged in: the old login is NOT touched here. It ends only after the pairing worked
        // (AuthSession.PairAsync with endOldLogin); a refused code keeps the old tokens exactly as they were.
        var keepOldLoginUntilPaired = loggedIn && chosen != ChooseOutcome.NeedsLogoutFirst;
        var result = await session.PairAsync(link.Code, deviceName, endOldLogin: keepOldLoginUntilPaired, cancellationToken);
        if (!result.Succeeded && keepOldLoginUntilPaired && old is not null)
        {
            await connection.SaveAsync(old, cancellationToken); // the address too goes back to how it was
        }

        return result.Problem switch
        {
            PairProblem.None => new PairingResult(PairingOutcome.Paired, null, UserName: result.UserName),
            // Logged in still (the old login was kept): stay on Connect and say why. Not logged in: Login, the password works.
            PairProblem.CodeRefused when keepOldLoginUntilPaired => OnConnect(result.Message!),
            PairProblem.CodeRefused => new PairingResult(PairingOutcome.GoToLogin, result.Message),
            _ => OnConnect(result.Message!), // too many tries, cannot reach, another server, a server error
        };
    }

    private static PairingResult OnConnect(string message) => new(PairingOutcome.ShowOnConnect, message);

    private sealed record Search(ConnectResult? Found, string? Problem);

    /// <summary>Walks the addresses in order and returns the first server that says it has the code's id. Sends no code and no token.</summary>
    private async Task<Search> FindServerAsync(PairingLink link, CancellationToken cancellationToken)
    {
        var sawOtherServer = false;
        string? otherProblem = null; // answered, but not a usable PhotoLibrary server
        string? cannotReach = null;
        string? notAllowed = null; // the home-network rule

        foreach (var address in link.Addresses)
        {
            switch (await home.CheckAsync(address, cancellationToken))
            {
                case HomeNetworkAnswer.NotHomeNetwork:
                    notAllowed ??= HomeNetwork.PlainHttpMessage;
                    continue; // nothing is sent to this address, not even the question
                case HomeNetworkAnswer.CannotFindName:
                    cannotReach ??= ConnectTexts.CannotReach(address);
                    continue;
            }

            var probe = await connector.ProbeAsync(address, cancellationToken, ServerTrust.QuestionTimeout);
            if (probe.Succeeded)
            {
                if (probe.Info!.ServerId == link.ServerId)
                {
                    return new Search(probe, null);
                }

                sawOtherServer = true;
            }
            else if (probe.Problem == ConnectProblem.CannotReach)
            {
                cannotReach ??= probe.Message;
            }
            else if (probe.Problem == ConnectProblem.PlainHttpOnInternet)
            {
                notAllowed ??= probe.Message;
            }
            else
            {
                otherProblem ??= probe.Message;
            }
        }

        var problem = sawOtherServer ? PairingTexts.OtherServer : otherProblem ?? cannotReach ?? notAllowed ?? PairingTexts.NotAPairingCode;
        return new Search(null, problem);
    }
}
