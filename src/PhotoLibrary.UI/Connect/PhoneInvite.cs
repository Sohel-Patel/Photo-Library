using PhotoLibrary.Contracts.Invites;
using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Connect;

/// <summary>Where the app goes after a scan of an invite.</summary>
public enum InviteOutcome
{
    /// <summary>The server was found and the invite is good: open the "Create your account" screen.</summary>
    Ready,

    /// <summary>The person is logged in already: ask <see cref="InviteOpenResult.Message"/>, then call <see cref="PhoneInvite.OpenAsync"/> again with <c>confirmed: true</c> (or do nothing on Cancel). Nothing was changed.</summary>
    NeedsConfirmation,

    /// <summary>Stay on the Connect screen and show the message. The invite is not used up (or never reached the server).</summary>
    ShowOnConnect,
}

/// <summary>What <see cref="PhoneInvite.OpenAsync"/> found. Never holds the code.</summary>
public sealed record InviteOpenResult(InviteOutcome Outcome, string? Message);

/// <summary>
/// The flow of an invite QR code, in plain C# (task 4.6g). Same order and same rules as <see cref="PhonePairing"/>:
/// <list type="number">
/// <item>read the text (<see cref="InviteLink.Parse"/>): not an invite, nothing else happens;</item>
/// <item>find the server of the code by its id (<see cref="ServerSearch"/>): nothing secret is sent to a server with another id;</item>
/// <item>the person is logged in already: ask first (nothing is changed until the answer);</item>
/// <item>save the server (another server logs the old one out; the same server keeps the old login until the new account is made),
/// then ask the server "is this invite still good?" (peek, changes nothing), so "expired" is said BEFORE a password is typed;</item>
/// <item><see cref="CreateAsync"/>: send the code, the name and the password in the one accept request. Nothing is saved until the new
/// tokens are saved.</item>
/// </list>
/// The code is kept in memory from <see cref="OpenAsync"/> until the account is made or the person leaves the screen; it is never saved,
/// never logged and never part of a message.
/// </summary>
public sealed class PhoneInvite(
    ServerConnection connection, ServerConnector connector, HomeNetwork home, ServerSwitcher switcher, AuthSession session)
{
    private string? _code;
    private SavedServer? _oldServer; // set when the person stays logged in to the same server until the new account is made

    /// <summary>The server's name for the "Create your account" screen. Null when no invite is open.</summary>
    public string? ServerName { get; private set; }

    /// <summary>The shortest password the server accepts. 0 when no invite is open.</summary>
    public int MinPasswordLength { get; private set; }

    public DateTimeOffset? ExpiresAtUtc { get; private set; }

    /// <summary>An invite was opened and the person has not made the account (or left) yet.</summary>
    public bool IsOpen => _code is not null;

    /// <param name="scanned">The text of the QR code.</param>
    /// <param name="confirmed">True after the person answered yes to the question of an earlier <see cref="InviteOutcome.NeedsConfirmation"/>. Everything is checked again.</param>
    public async Task<InviteOpenResult> OpenAsync(string? scanned, bool confirmed, CancellationToken cancellationToken)
    {
        Clear();
        if (InviteLink.Parse(scanned).Link is not { } link)
        {
            return OnConnect(InviteTexts.NotAnInvite);
        }

        var search = await ServerSearch.FindAsync(home, connector, link.Addresses, link.ServerId, link.Key, InviteTexts.NotAnInvite, cancellationToken);
        if (search.Found is not { } found)
        {
            return OnConnect(search.Problem!);
        }

        var old = connection.Current;
        var loggedIn = old is not null && await session.IsLoggedInAsync(cancellationToken);
        if ((loggedIn || found.ReplacesKey) && !confirmed)
        {
            return new InviteOpenResult(
                InviteOutcome.NeedsConfirmation,
                !found.ReplacesKey ? InviteTexts.LoggedInQuestion
                : loggedIn ? $"{InviteTexts.NewKeyQuestion} {InviteTexts.LoggedInQuestion}"
                : InviteTexts.NewKeyQuestion);
        }

        var chosen = await switcher.ChooseAsync(found, cancellationToken);
        if (chosen == ChooseOutcome.NeedsLogoutFirst)
        {
            await switcher.SwitchAsync(found, cancellationToken); // the person was told they will be logged out of the old server
        }

        var keepOldLogin = loggedIn && chosen == ChooseOutcome.SameServerNewAddress;
        var peek = await session.PeekInviteAsync(link.Code, cancellationToken);
        if (!peek.Succeeded)
        {
            if (keepOldLogin && old is not null)
            {
                await connection.PutBackAsync(old, cancellationToken); // the address too goes back to how it was
            }

            return OnConnect(peek.Problem == InviteProblem.Refused ? InviteTexts.Refusal(peek.Message!) : peek.Message!);
        }

        _code = link.Code;
        _oldServer = keepOldLogin ? old : null;
        ServerName = peek.Info!.ServerName;
        MinPasswordLength = peek.Info.MinPasswordLength;
        ExpiresAtUtc = peek.Info.ExpiresAtUtc;
        return new InviteOpenResult(InviteOutcome.Ready, null);
    }

    /// <summary>Makes the account and logs the phone in. The invite stays open after a refused name or password, a busy server or a network problem; it is closed after success and after a refused invite.</summary>
    public async Task<InviteAcceptResult> CreateAsync(string userName, string password, string deviceName, CancellationToken cancellationToken)
    {
        if (_code is null)
        {
            return new InviteAcceptResult(InviteProblem.Refused, InviteTexts.InviteNotValid, null);
        }

        var result = await session.AcceptInviteAsync(_code, userName, password, deviceName, endOldLogin: _oldServer is not null, cancellationToken);
        if (result.Succeeded)
        {
            Clear();
        }
        else if (result.Problem == InviteProblem.Refused)
        {
            await AbandonAsync(cancellationToken); // the invite is dead: the old login and address stay as they were
        }

        return result;
    }

    /// <summary>The person left the "Create your account" screen without making the account: the old address (and so the old login) is put back.</summary>
    public async Task AbandonAsync(CancellationToken cancellationToken)
    {
        var old = _oldServer;
        Clear();
        if (old is not null)
        {
            await connection.PutBackAsync(old, cancellationToken);
        }
    }

    private void Clear()
    {
        _code = null;
        _oldServer = null;
        ServerName = null;
        MinPasswordLength = 0;
        ExpiresAtUtc = null;
    }

    private static InviteOpenResult OnConnect(string message) => new(InviteOutcome.ShowOnConnect, message);
}
