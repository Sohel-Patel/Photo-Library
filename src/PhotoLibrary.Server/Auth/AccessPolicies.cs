using Microsoft.AspNetCore.Authorization;
using PhotoLibrary.Contracts.Auth;

namespace PhotoLibrary.Server.Auth;

/// <summary>
/// The access levels of the API (task 4.6d). Every endpoint under <c>/api/v1</c> has exactly ONE of these, or is open to
/// everybody (<c>AllowAnonymous</c>): the test <c>EveryEndpoint_HasExactlyOneAccessLevel</c> reads the endpoint list of the
/// real app and fails when one has none, so a new endpoint can never be forgotten.
/// </summary>
public static class AccessPolicies
{
    /// <summary>Any logged-in account, the admin too (who am I, log out, change my own password).</summary>
    public const string AnyAccount = "AnyAccount";

    /// <summary>A member only (role User): everything that touches a library. The admin has no library and gets 403.</summary>
    public const string MemberOnly = "MemberOnly";

    /// <summary>The admin only: the server's own pages.</summary>
    public const string AdminOnly = "AdminOnly";

    public static readonly IReadOnlyList<string> All = [AnyAccount, MemberOnly, AdminOnly];

    public static void Add(AuthorizationOptions options)
    {
        options.AddPolicy(AnyAccount, policy => policy.RequireAuthenticatedUser());
        options.AddPolicy(MemberOnly, policy => policy.RequireAuthenticatedUser().RequireRole(Roles.User));
        options.AddPolicy(AdminOnly, policy => policy.RequireAuthenticatedUser().RequireRole(Roles.Admin));
    }
}
