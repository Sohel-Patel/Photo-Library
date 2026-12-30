using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.UI.Connect;

/// <summary>The words of the invite flow on the phone, in simple words (task 4.6g).</summary>
public static class InviteTexts
{
    public const string NotAnInvite = "This is not a PhotoLibrary invite.";

    /// <summary>The server said 429. Calm: the invite is probably fine, the app only tried too often.</summary>
    public const string TooManyTries = "Too many tries. Wait a minute, then try again.";

    /// <summary>Shown under a refused invite (used, expired, cancelled, not valid).</summary>
    public const string AskForNewInvite = "Ask the person who runs the server for a new invite, then scan it.";

    public const string InviteNotValid = "This invite is not valid.";

    public const string NameEmpty = "Type the name you want to use.";

    public const string PasswordEmpty = "Type a password.";

    public const string PasswordsDiffer = "The two passwords are not the same.";

    /// <summary>The question when somebody scans an invite on a phone that is logged in already.</summary>
    public const string LoggedInQuestion = "Make a new account on this phone? You will be logged out of the account you use now.";

    /// <summary>Asked when the invite names another key than the one this phone saved for the same server (task 5.4e).</summary>
    public const string NewKeyQuestion =
        "This server has another security key than the one this phone knows. Go on only if the person who runs the server showed you this invite.";

    /// <summary>The refusal and the next step, for the Connect screen (<c>scan-error</c>).</summary>
    public static string Refusal(string message) => $"{message} {AskForNewInvite}";
}

/// <summary>The result of reading the text of a QR code as an invite: a link, or null when it is not one.</summary>
public sealed record InviteLinkResult(InviteLink? Link)
{
    public bool IsValid => Link is not null;
}

/// <summary>
/// What an invite QR code says: the server's addresses, its id and the one-time code (task 4.6g). The text is made by the server
/// (<c>InviteService</c> through <c>PairingLinkBuilder</c>): <c>http(s)://host[:port]/invite#v=1&amp;id=&lt;32 hex&gt;&amp;code=&lt;22 characters&gt;[&amp;also=...]</c>.
/// The same strict rules as <see cref="PairingLink"/> (it is the same reader; only the path differs). The code is a secret, so
/// <see cref="ToString"/> never prints it.
/// </summary>
public sealed class InviteLink
{
    private InviteLink(PairingLink link) => Link = link;

    private PairingLink Link { get; }

    public IReadOnlyList<Uri> Addresses => Link.Addresses;

    public Guid ServerId => Link.ServerId;

    public KeyInLink? Key => Link.Key;

    /// <summary>The secret one-time code. Lives in memory only.</summary>
    public string Code => Link.Code;

    public override string ToString() => $"InviteLink({Addresses.Count} address(es), server {ServerId:N}, code hidden)";

    public static InviteLinkResult Parse(string? text) =>
        new(PairingLink.ParseCore(text, "/invite") is { } link ? new InviteLink(link) : null);
}
