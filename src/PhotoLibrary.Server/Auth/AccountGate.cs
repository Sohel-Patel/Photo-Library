using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Data;

namespace PhotoLibrary.Server.Auth;

/// <summary>What the server knows about an account right now, kept in memory.</summary>
/// <param name="Role"><see cref="Roles.Admin"/> or <see cref="Roles.User"/>.</param>
/// <param name="DisabledAtUtc">Set while the admin has the account turned off.</param>
/// <param name="Epoch">The "sign-out epoch": 0 until the account was signed out or turned off, then the time (ticks) of the latest one.
/// Every access token and every signed file link carries the epoch it was made in; an older one is refused.</param>
public sealed record AccountState(string Role, DateTime? DisabledAtUtc, long Epoch)
{
    public bool IsDisabled => DisabledAtUtc is not null;
}

/// <summary>Why an access token is refused by <see cref="AccountGate"/>.</summary>
public enum TokenRefusal
{
    None,

    /// <summary>The account was deleted (or never existed).</summary>
    Gone,

    /// <summary>The admin turned the account off.</summary>
    Disabled,

    /// <summary>The token was made before the latest "sign out of all phones" / reset / turn off.</summary>
    SignedOut,

    /// <summary>The role inside the token is not the account's role any more.</summary>
    RoleChanged,
}

/// <summary>
/// Task 4.6d. A small in-memory table (user id to <see cref="AccountState"/>) that is asked on EVERY request that has an
/// access token, and by every signed file link. That is what makes "turn off" and "sign out of all phones" work at once:
/// an access token cannot be revoked, so the server looks at the account each time. A user is read from the database the
/// first time it is asked for; <see cref="AccountStateService"/> (the only code that changes these facts) calls
/// <see cref="RefreshAsync"/> in the same process right after the change. A change made by ANOTHER program (the reset of the admin
/// password on the server PC, task 4.10) is seen because an entry older than <c>Auth:AccountGateRefreshSeconds</c> is read again (Q4).
/// </summary>
public sealed class AccountGate(IServiceScopeFactory scopes, TimeProvider time, IOptionsMonitor<AuthOptions> auth)
{
    /// <summary>The claim in an access token that holds the sign-out epoch it was made in (<see cref="TokenIssuer"/>).</summary>
    public const string EpochClaim = "ep";

    private readonly ConcurrentDictionary<Guid, Entry> _table = new();

    /// <summary>The state of an account, or null when there is no such account.</summary>
    public async Task<AccountState?> GetAsync(Guid userId, CancellationToken cancellationToken) =>
        _table.TryGetValue(userId, out var entry) && !IsOld(entry) ? entry.State : await RefreshAsync(userId, cancellationToken);

    /// <summary>Reads the account from the database again (after a change). Null, and forgotten, when it is gone.</summary>
    public async Task<AccountState?> RefreshAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();

        var user = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.DisabledAtUtc, u.SignedOutAtUtc })
            .SingleOrDefaultAsync(cancellationToken);
        if (user is null)
        {
            _table.TryRemove(userId, out _);
            return null;
        }

        var isAdmin = await (from ur in db.UserRoles
                             join r in db.Roles on ur.RoleId equals r.Id
                             where ur.UserId == userId && r.Name == Roles.Admin
                             select ur.UserId).AnyAsync(cancellationToken);
        var state = new AccountState(isAdmin ? Roles.Admin : Roles.User, user.DisabledAtUtc, EpochOf(user.SignedOutAtUtc));
        _table[userId] = new Entry(state, time.GetUtcNow());
        return state;
    }

    /// <summary>The number to put into a token or a link made now for this account (0 when it was never signed out).</summary>
    public static long EpochOf(DateTime? signedOutAtUtc) => signedOutAtUtc?.Ticks ?? 0;

    /// <summary>
    /// The epoch for a signed link, from memory only (no database): the owner of a link is the person whose request makes it,
    /// and that request's token was just checked by <see cref="CheckTokenAsync"/>, which loaded the account.
    /// </summary>
    public long EpochOfCached(Guid userId) => _table.TryGetValue(userId, out var entry) ? entry.State.Epoch : 0;

    /// <summary>Is the owner of a signed file link allowed to open files now? The caller still checks the signature (with <see cref="AccountState.Epoch"/>).</summary>
    public async Task<AccountState?> GetForLinkAsync(Guid ownerId, CancellationToken cancellationToken)
    {
        var state = await GetAsync(ownerId, cancellationToken);
        return state is { IsDisabled: false, Role: Roles.User } ? state : null; // the admin has no library: no link of it works
    }

    /// <summary>Checks the claims of an access token that has already been verified by its signature and its end time.</summary>
    public async Task<TokenRefusal> CheckTokenAsync(ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(principal.FindFirstValue(AuthClaims.UserId), out var userId))
        {
            return TokenRefusal.Gone;
        }

        var state = await GetAsync(userId, cancellationToken);
        if (state is null)
        {
            return TokenRefusal.Gone;
        }

        if (state.IsDisabled)
        {
            return TokenRefusal.Disabled;
        }

        // A token made before the epoch existed has no claim: that is epoch 0.
        var tokenEpoch = long.TryParse(principal.FindFirstValue(EpochClaim), out var parsed) ? parsed : 0;
        if (tokenEpoch != state.Epoch)
        {
            return TokenRefusal.SignedOut;
        }

        return principal.FindFirstValue(AuthClaims.Role) == state.Role ? TokenRefusal.None : TokenRefusal.RoleChanged;
    }

    private bool IsOld(Entry entry) =>
        time.GetUtcNow() - entry.ReadAt >= TimeSpan.FromSeconds(auth.CurrentValue.AccountGateRefreshSeconds);

    /// <summary>An account as it was read, and when.</summary>
    private sealed record Entry(AccountState State, DateTimeOffset ReadAt);
}
