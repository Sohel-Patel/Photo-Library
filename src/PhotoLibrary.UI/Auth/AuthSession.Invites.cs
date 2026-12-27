using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Devices;
using PhotoLibrary.Contracts.Invites;
using PhotoLibrary.UI.Connect;
using PhotoLibrary.UI.Setup;

namespace PhotoLibrary.UI.Auth;

/// <summary>Why an invite did not work (task 4.6g).</summary>
public enum InviteProblem
{
    None,

    /// <summary>The server refused the invite: already used, expired, cancelled or not valid (the message is the server's own words).</summary>
    Refused,

    /// <summary>The name or the password was refused (400). The invite is NOT used up: the person can change it and try again.</summary>
    BadFields,

    /// <summary>The server said 429. The invite was not looked at and may still work in a minute.</summary>
    TooManyTries,

    CannotReach,

    /// <summary>Another server answered at the address. Nothing was sent.</summary>
    DifferentServer,

    /// <summary>Anything else (a server error, an answer the app does not understand).</summary>
    Other,
}

/// <summary>The answer to "is this invite still good?". <see cref="Info"/> only when <see cref="Problem"/> is None.</summary>
public sealed record InvitePeekResult(InviteProblem Problem, string? Message, InvitePeekResponse? Info)
{
    public bool Succeeded => Problem == InviteProblem.None;
}

/// <summary>
/// The answer to "make my account". Never holds the invite code or the password. For <see cref="InviteProblem.BadFields"/> the
/// words for the name and the password are in <see cref="NameError"/> and <see cref="PasswordError"/> (one of them, or both).
/// </summary>
public sealed record InviteAcceptResult(InviteProblem Problem, string? Message, string? UserName, string? NameError = null, string? PasswordError = null)
{
    public bool Succeeded => Problem == InviteProblem.None;
}

public sealed partial class AuthSession
{
    /// <summary>
    /// The second wall of "the admin is not for the phone" (task 4.6g): a phone app never saves a token whose role is Admin, whatever
    /// the server said. The real wall is the server (403 on every photo address); this one covers a server that forgot the rule.
    /// A token the app cannot read (not a JWT) is not refused: only a readable <c>role = Admin</c> is.
    /// </summary>
    private bool RefusesAdminToken(TokenResponse tokens) =>
        client == LoginClients.Phone && AccessTokenFacts.IsAdmin(tokens.AccessToken);

    /// <summary>
    /// "Is this invite still good?" (<c>POST invites/peek</c>, no login, changes nothing). The request goes through the guarded chain,
    /// which asks the server who it is first, so another server at the address never gets the code.
    /// </summary>
    public async Task<InvitePeekResult> PeekInviteAsync(string code, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsJsonAsync("api/v1/invites/peek", new InvitePeekRequest { Code = code }, cancellationToken);
        }
        catch (DifferentServerException different)
        {
            return new InvitePeekResult(InviteProblem.DifferentServer, different.Message, null);
        }
        catch (HttpRequestException)
        {
            return new InvitePeekResult(InviteProblem.CannotReach, CannotReachServer, null);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return new InvitePeekResult(InviteProblem.TooManyTries, InviteTexts.TooManyTries, null);
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new InvitePeekResult(
                    InviteProblem.Refused, await ReadProblemTitleAsync(response, cancellationToken) ?? InviteTexts.InviteNotValid, null);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new InvitePeekResult(InviteProblem.Other, $"The invite could not be checked (the server answered {(int)response.StatusCode}).", null);
            }

            InvitePeekResponse? info;
            try
            {
                info = await response.Content.ReadFromJsonAsync<InvitePeekResponse>(cancellationToken);
            }
            catch (JsonException)
            {
                info = null;
            }

            return info is null
                ? new InvitePeekResult(InviteProblem.Other, "The server sent an answer the app does not understand.", null)
                : new InvitePeekResult(InviteProblem.None, null, info);
        }
    }

    /// <summary>
    /// Makes the account and logs this phone in (<c>POST invites/accept</c>). On success the tokens are saved like after a login; on any
    /// failure nothing is saved. A refused name or password (400) leaves the invite unused. The code and the password are only ever in the
    /// body of this one request: never in a message, an exception or a log.
    /// </summary>
    /// <param name="endOldLogin">
    /// This phone is logged in to the same server already and the person agreed to make a new account instead. The old login stays
    /// untouched until the new one is saved (like <see cref="PairAsync(string, string, bool, CancellationToken)"/>).
    /// </param>
    public async Task<InviteAcceptResult> AcceptInviteAsync(
        string code, string userName, string password, string deviceName, bool endOldLogin, CancellationToken cancellationToken)
    {
        var name = DeviceNames.FromPhone(deviceName, null);
        var oldTokens = endOldLogin ? await store.ReadAsync(cancellationToken) : null;
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsJsonAsync(
                "api/v1/invites/accept",
                new InviteAcceptRequest { Code = code, UserName = userName.Trim(), Password = password, DeviceName = name },
                cancellationToken);
        }
        catch (DifferentServerException different)
        {
            return new InviteAcceptResult(InviteProblem.DifferentServer, different.Message, null);
        }
        catch (HttpRequestException)
        {
            return new InviteAcceptResult(InviteProblem.CannotReach, CannotReachServer, null);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return new InviteAcceptResult(InviteProblem.TooManyTries, InviteTexts.TooManyTries, null);
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new InviteAcceptResult(
                    InviteProblem.Refused, await ReadProblemTitleAsync(response, cancellationToken) ?? InviteTexts.InviteNotValid, null);
            }

            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                var problem = await ApiOutcome.FromAsync<Unit>(response, cancellationToken);
                var nameError = problem.ErrorFor("userName");
                var passwordError = problem.ErrorFor("password");
                return new InviteAcceptResult(
                    InviteProblem.BadFields,
                    nameError is null && passwordError is null ? problem.Message : null,
                    null,
                    nameError,
                    passwordError);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new InviteAcceptResult(
                    InviteProblem.Other, $"The account could not be made (the server answered {(int)response.StatusCode}).", null);
            }

            PairResponse? answer;
            try
            {
                answer = await response.Content.ReadFromJsonAsync<PairResponse>(cancellationToken);
            }
            catch (JsonException)
            {
                answer = null;
            }

            if (answer?.Tokens is null)
            {
                return new InviteAcceptResult(InviteProblem.Other, "The server sent an answer the app does not understand.", null);
            }

            if (RefusesAdminToken(answer.Tokens))
            {
                return new InviteAcceptResult(InviteProblem.Other, AdminNotOnPhoneText, null);
            }

            await SaveAsync(answer.Tokens, response, cancellationToken);
            if (oldTokens is not null)
            {
                await LogOutOldDeviceAsync(oldTokens, cancellationToken);
            }

            LoggedOutNotice = null;
            LoginStateChanged?.Invoke();
            return new InviteAcceptResult(InviteProblem.None, null, answer.UserName);
        }
    }
}

/// <summary>Reads facts out of an access token (a JWT) without checking its signature: the server does that.</summary>
internal static class AccessTokenFacts
{
    /// <summary>The phone's second wall: the admin account is not for the phone.</summary>
    public static bool IsAdmin(string accessToken) =>
        string.Equals(Read(accessToken, "role"), Roles.Admin, StringComparison.OrdinalIgnoreCase);

    /// <summary>The user name, spelled exactly like in the server's answer to <c>auth/me</c>. Null when the token cannot be read.</summary>
    public static string? UserName(string accessToken) => Read(accessToken, "name");

    private static string? Read(string accessToken, string fact)
    {
        var parts = accessToken.Split('.');
        if (parts.Length != 3)
        {
            return null;
        }

        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');
            using var json = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty(fact, out var value)
                && value.ValueKind == JsonValueKind.String
                    ? value.GetString()
                    : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }
}
