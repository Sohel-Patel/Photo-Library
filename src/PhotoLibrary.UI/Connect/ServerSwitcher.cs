using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Connect;

/// <summary>What happened when the person chose a server that works.</summary>
public enum ChooseOutcome
{
    /// <summary>A server was saved. The person must log in to it.</summary>
    SavedNewServer,

    /// <summary>The same server (same id) at a new address: the new address was saved and the login is kept.</summary>
    SameServerNewAddress,

    /// <summary>Another server, and the person is logged in to the old one: ask first, then call <see cref="ServerSwitcher.SwitchAsync"/>.</summary>
    NeedsLogoutFirst,
}

/// <summary>
/// Chooses the server after <see cref="ServerConnector"/> said it works. The id from <c>server/info</c> tells the
/// cases apart: the same server at a new address (the router gave the computer another IP) keeps the login; another
/// server never gets the old server's tokens.
/// </summary>
public sealed class ServerSwitcher(ServerConnection connection, ServerConnector connector, AuthSession session)
{
    /// <param name="found">A result that <see cref="ConnectResult.Succeeded"/>.</param>
    public async Task<ChooseOutcome> ChooseAsync(ConnectResult found, CancellationToken cancellationToken)
    {
        var server = found.ToSavedServer();
        var old = connection.Current;

        if (old is not null && old.ServerId == server.ServerId && found.ReplacesKey)
        {
            // A QR code with a new key (task 5.4e). The id alone proves nothing, so the old login never goes there: it is deleted BEFORE the new key is
            // saved, and the person logs in again. The backup list belongs to the server id and the account: it stays.
            await session.ForgetLocallyAsync(cancellationToken);
            await connection.SaveAsync(server, cancellationToken, found.KeyWasChecked);
            return ChooseOutcome.SavedNewServer;
        }

        if (old is not null && old.ServerId == server.ServerId)
        {
            if (old.KeyFromFirstContact && old.PublicKey == server.PublicKey && !found.KeyWasChecked)
            {
                server = server with { KeyFromFirstContact = true }; // typing the address again does not check the key
            }

            await connection.SaveAsync(server, cancellationToken); // new address and name, the login stays
            return ChooseOutcome.SameServerNewAddress;
        }

        if (old is not null && await session.IsLoggedInAsync(cancellationToken))
        {
            return ChooseOutcome.NeedsLogoutFirst;
        }

        await connection.SaveAsync(server, cancellationToken, found.KeyWasChecked);
        return ChooseOutcome.SavedNewServer;
    }

    /// <summary>
    /// The person said yes to "you will be logged out of the old server": log out, then save the new server.
    /// The old server is told only when it still answers at its address AND is still the same server: the logout carries
    /// the old access token, which must not go to some other server. Otherwise the tokens are only deleted here.
    /// </summary>
    public async Task SwitchAsync(ConnectResult found, CancellationToken cancellationToken)
    {
        var server = found.ToSavedServer();
        var old = connection.Current;

        var oldStillThere = old is not null
            && await connector.ProbeAsync(old.Address, cancellationToken, key: old.Pin) is { Succeeded: true, Info.ServerId: { } id }
            && id == old.ServerId;

        if (oldStillThere)
        {
            await session.LogoutAsync(cancellationToken); // tells the old server, then deletes the tokens
        }
        else
        {
            await session.ForgetLocallyAsync(cancellationToken);
        }

        await connection.SaveAsync(server, cancellationToken, found.KeyWasChecked);
    }
}
