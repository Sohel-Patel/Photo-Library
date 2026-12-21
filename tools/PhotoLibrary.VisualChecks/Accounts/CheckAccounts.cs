using System.Net.Http.Headers;
using System.Net.Http.Json;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Invites;

namespace PhotoLibrary.VisualChecks.Accounts;

/// <summary>
/// The two accounts every check server has since task 4.6c: ONE admin (runs the server, owns no photos) and ONE member
/// (the dev user: owns the photos, logs the phone or the web page in). The way a real family does it:
/// the setup makes the admin, the admin makes an invite, and the member accepts it with the dev user name and password.
/// A check uses <see cref="Admin"/> only for admin calls (<c>admin/...</c>) and <see cref="Member"/> for everything else.
/// </summary>
public sealed class CheckAccounts
{
    /// <summary>The name of the made-up admin of a check's own server.</summary>
    public const string AdminUserName = "check-admin";

    /// <summary>What the check calls its phone when it accepts the invite.</summary>
    public const string DeviceName = "Visual checks (invite)";

    /// <summary>What the check calls the admin's own login (the check's setup and its admin calls).</summary>
    public const string AdminDeviceName = "Visual checks (admin)";

    /// <summary>True for a login that the check tool itself made (not a phone's). A check that counts "the phone's devices" must skip these.</summary>
    public static bool IsOwnLogin(string deviceName) => deviceName is AdminDeviceName or DeviceName;

    private CheckAccounts(DevCredentials admin, DevCredentials member)
    {
        Admin = admin;
        Member = member;
    }

    /// <summary>The admin of the check's server (a made-up name and a random password). Only for <c>admin/...</c> calls.</summary>
    public DevCredentials Admin { get; }

    /// <summary>The member: the dev user and the dev password. For photos, the trash, uploads and the phone's login.</summary>
    public DevCredentials Member { get; }

    /// <summary>
    /// Makes the admin with the setup, then an invite as the admin, then the member by accepting the invite.
    /// Needs a server that has no account yet. Throws <see cref="VisualCheckException"/> with the answer's status when a step fails
    /// (never with a password or the invite code).
    /// </summary>
    /// <param name="http">Its base address is the server. Its default headers are not changed.</param>
    /// <param name="member">The dev user (PL_DEV_USER / PL_DEV_PASSWORD), or any made-up member.</param>
    public static async Task<CheckAccounts> SetUpAsync(HttpClient http, DevCredentials member, string serverName, CancellationToken cancellationToken)
    {
        var admin = DevCredentials.Create(AdminUserName, MadeUpPassword());

        using (var setup = await http.PostAsJsonAsync(
                   "api/v1/setup", new SetupRequest { UserName = admin.UserName, Password = admin.Password, ServerName = serverName }, cancellationToken))
        {
            await RequireAsync(setup, "the setup (the admin)");
        }

        string accessToken;
        using (var login = await http.PostAsJsonAsync(
                   "api/v1/auth/login",
                   new LoginRequest { UserName = admin.UserName, Password = admin.Password, DeviceName = AdminDeviceName },
                   cancellationToken))
        {
            await RequireAsync(login, "the admin's login");
            accessToken = (await login.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken))?.AccessToken
                ?? throw new VisualCheckException("The admin's login answer was empty.");
        }

        string code;
        using (var invite = new HttpRequestMessage(HttpMethod.Post, "api/v1/admin/invites") { Content = JsonContent.Create(new InviteCreateRequest { Label = "check member" }) })
        {
            invite.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var made = await http.SendAsync(invite, cancellationToken);
            await RequireAsync(made, "the admin's invite");
            var created = await made.Content.ReadFromJsonAsync<InviteCreatedResponse>(cancellationToken)
                ?? throw new VisualCheckException("The invite answer was empty.");
            code = CodeOf(created.InviteLink);
        }

        using (var accept = await http.PostAsJsonAsync(
                   "api/v1/invites/accept",
                   new InviteAcceptRequest { Code = code, UserName = member.UserName, Password = member.Password, DeviceName = DeviceName },
                   cancellationToken))
        {
            await RequireAsync(accept, "accepting the invite (the member). Does the dev user name follow the rules for a member name (3 to 32 characters, not the admin's name)?");
        }

        return new CheckAccounts(admin, member);
    }

    /// <summary>
    /// Adds one more member to a check's server the way a family does it: the admin makes an invite, the new person accepts it
    /// (task 4.6e, check 4.6). Throws <see cref="VisualCheckException"/> with the status when a step fails (never a password or a code).
    /// </summary>
    /// <param name="http">Its base address is the server. Its default headers are not changed.</param>
    /// <param name="admin">The admin of that server (<see cref="CheckAccounts.Admin"/>).</param>
    public static async Task AddMemberAsync(HttpClient http, DevCredentials admin, DevCredentials member, CancellationToken cancellationToken)
    {
        string accessToken;
        using (var login = await http.PostAsJsonAsync(
                   "api/v1/auth/login",
                   new LoginRequest { UserName = admin.UserName, Password = admin.Password, DeviceName = AdminDeviceName },
                   cancellationToken))
        {
            await RequireAsync(login, "the admin's login");
            accessToken = (await login.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken))?.AccessToken
                ?? throw new VisualCheckException("The admin's login answer was empty.");
        }

        string code;
        using (var invite = new HttpRequestMessage(HttpMethod.Post, "api/v1/admin/invites") { Content = JsonContent.Create(new InviteCreateRequest { Label = member.UserName }) })
        {
            invite.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var made = await http.SendAsync(invite, cancellationToken);
            await RequireAsync(made, "the admin's invite");
            var created = await made.Content.ReadFromJsonAsync<InviteCreatedResponse>(cancellationToken)
                ?? throw new VisualCheckException("The invite answer was empty.");
            code = CodeOf(created.InviteLink);
        }

        using var accept = await http.PostAsJsonAsync(
            "api/v1/invites/accept",
            new InviteAcceptRequest { Code = code, UserName = member.UserName, Password = member.Password, DeviceName = DeviceName },
            cancellationToken);
        await RequireAsync(accept, $"accepting the invite of {member.UserName}");
    }

    /// <summary>The secret code inside an invite link (<c>.../invite#v=1&amp;id=...&amp;code=...</c>).</summary>
    public static string CodeOf(string inviteLink)
    {
        var hash = inviteLink.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
        {
            foreach (var part in inviteLink[(hash + 1)..].Split('&'))
            {
                if (part.StartsWith("code=", StringComparison.Ordinal) && part.Length > "code=".Length)
                {
                    return Uri.UnescapeDataString(part["code=".Length..]);
                }
            }
        }

        throw new VisualCheckException("The invite link has no code.");
    }

    /// <summary>A random password for a made-up account: long, and with every kind of character the server may ask for.</summary>
    public static string MadeUpPassword() => Guid.NewGuid().ToString("N") + "Aa1";

    private static async Task RequireAsync(HttpResponseMessage response, string what)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        // The body holds field names and words only (never a password or a code), so it is safe to show.
        var body = await response.Content.ReadAsStringAsync();
        throw new VisualCheckException($"Setting up the check's accounts failed at {what}: HTTP {(int)response.StatusCode} {(body.Length > 300 ? body[..300] : body)}");
    }
}
