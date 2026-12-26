using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Connect;

public enum StartPage
{
    /// <summary>"Connect to your server": no server chosen, or the saved address is not the server the person logged in to.</summary>
    Connect,

    /// <summary>A server is chosen, nobody is logged in.</summary>
    Login,

    /// <summary>A server is chosen and the person is logged in.</summary>
    Home,
}

/// <summary>Where the app starts, and what to tell the person on the way.</summary>
/// <param name="Notice">A message for the Connect screen (why the person is sent there). Null when there is none.</param>
/// <param name="ServerReachable">
/// For <see cref="StartPage.Home"/>: false when the server did not answer. The person stays logged in (a phone is
/// often away from home) and Home says that the server cannot be reached right now.
/// </param>
public sealed record StartDecision(StartPage Page, string? Notice = null, bool ServerReachable = true);

/// <summary>
/// Decides the first screen when the app starts:
/// <list type="bullet">
/// <item>no saved server: Connect;</item>
/// <item>a saved server, no login: Login;</item>
/// <item>a saved server and a login: the server is asked who it is (<see cref="ServerTrust"/>, no token is sent for that
/// question). Same id: Home. Not answering: Home, still logged in. Another server, or an address that is not a PhotoLibrary
/// server any more: Connect. No token goes to a place the person did not log in to.</item>
/// </list>
/// </summary>
public sealed class AppStart(ServerConnection connection, ServerTrust trust, AuthSession session)
{
    public async Task<StartDecision> DecideAsync(CancellationToken cancellationToken)
    {
        await connection.LoadAsync(cancellationToken);
        var saved = connection.Current;
        if (saved is null)
        {
            return new StartDecision(StartPage.Connect);
        }

        if (!await session.IsLoggedInAsync(cancellationToken))
        {
            return new StartDecision(StartPage.Login);
        }

        trust.Reset(); // a start always asks: the phone may have been switched off, or carried to another network, since the last yes
        return await trust.VerifyAsync(cancellationToken) switch
        {
            TrustAnswer.Verified => new StartDecision(StartPage.Home),
            TrustAnswer.CannotReach => new StartDecision(StartPage.Home, ServerReachable: false),
            // Another server is at the saved address, but the app looks for its own one first (task 4.9d). When it finds nothing,
            // ServerTrust.DifferentServerFound sends the person to Connect. Nothing private goes anywhere meanwhile.
            _ when trust.IsSearchingFirst => new StartDecision(StartPage.Home, ServerReachable: false),
            _ => new StartDecision(StartPage.Connect, ConnectTexts.NotTheServerYouLoggedInTo(saved.Address)),
        };
    }
}
