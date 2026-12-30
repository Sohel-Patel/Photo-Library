using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Family;

/// <summary>Task 4.6d: every endpoint of the API has exactly one access level, and the list below is the plan's table.</summary>
public sealed class AccessLevelTests
{
    private const string Open = "Nobody logged in";

    /// <summary>The plan's table, one line per endpoint: "METHOD pattern", then its level.</summary>
    private static readonly Dictionary<string, string> Expected = new()
    {
        // Nobody logged in
        ["GET /api/v1/server/info"] = Open,
        ["POST /api/v1/server/prove"] = Open, // the phone sends no token before it knows who answers (task 4.9)
        ["POST /api/v1/setup"] = Open,
        ["GET /api/v1/setup/state"] = Open,
        ["GET /api/v1/setup/drives"] = Open,
        ["POST /api/v1/setup/check-folder"] = Open,
        ["POST /api/v1/setup/storage"] = Open,
        ["POST /api/v1/auth/login"] = Open,
        ["POST /api/v1/auth/refresh"] = Open,
        ["POST /api/v1/auth/recover"] = Open, // the admin's recovery code is the proof (task 4.10)
        ["POST /api/v1/devices/pair"] = Open,
        ["POST /api/v1/invites/peek"] = Open,
        ["POST /api/v1/invites/accept"] = Open,
        ["GET /api/v1/files/{id:guid}/{kind}"] = Open, // signed links: the link is the proof

        // Any logged-in account
        ["GET /api/v1/auth/me"] = AccessPolicies.AnyAccount,
        ["POST /api/v1/auth/logout"] = AccessPolicies.AnyAccount,
        ["POST /api/v1/auth/password"] = AccessPolicies.AnyAccount,

        // Member only
        ["GET /api/v1/assets"] = AccessPolicies.MemberOnly,
        ["POST /api/v1/assets/check"] = AccessPolicies.MemberOnly,
        ["POST /api/v1/assets/deleted/forget"] = AccessPolicies.MemberOnly,
        ["GET /api/v1/assets/{id:guid}/thumbnail"] = AccessPolicies.MemberOnly,
        ["GET /api/v1/assets/{id:guid}/original"] = AccessPolicies.MemberOnly,
        ["DELETE /api/v1/assets/{id:guid}"] = AccessPolicies.MemberOnly,
        ["POST /api/v1/assets/{id:guid}/restore"] = AccessPolicies.MemberOnly,
        ["POST /api/v1/assets/trash"] = AccessPolicies.MemberOnly,
        ["POST /api/v1/assets/restore"] = AccessPolicies.MemberOnly,
        ["GET /api/v1/timeline/buckets"] = AccessPolicies.MemberOnly,
        ["GET /api/v1/trash"] = AccessPolicies.MemberOnly,
        ["DELETE /api/v1/trash/{id:guid}"] = AccessPolicies.MemberOnly,
        ["POST /api/v1/trash/empty"] = AccessPolicies.MemberOnly,
        ["GET /api/v1/server/status"] = AccessPolicies.MemberOnly,
        ["GET /api/v1/server/key"] = AccessPolicies.MemberOnly,
        ["POST /api/v1/devices/pairing-codes"] = AccessPolicies.MemberOnly,
        ["GET /api/v1/devices/pairing-codes/{id:guid}"] = AccessPolicies.MemberOnly,
        ["DELETE /api/v1/devices/pairing-codes/{id:guid}"] = AccessPolicies.MemberOnly,
        ["DELETE /api/v1/devices/{id:guid}"] = AccessPolicies.MemberOnly,

        ["ANY /api/v1/uploads/{TusFileId?}"] = AccessPolicies.MemberOnly, // tus: create, resume, check, delete

        // Admin only
        ["GET /api/v1/admin/library-report"] = AccessPolicies.AdminOnly,
        ["GET /api/v1/admin/phone-addresses"] = AccessPolicies.AdminOnly,
        ["POST /api/v1/admin/invites"] = AccessPolicies.AdminOnly,
        ["GET /api/v1/admin/invites"] = AccessPolicies.AdminOnly,
        ["DELETE /api/v1/admin/invites/{id:guid}"] = AccessPolicies.AdminOnly,
        ["GET /api/v1/admin/overview"] = AccessPolicies.AdminOnly,
        ["GET /api/v1/admin/users"] = AccessPolicies.AdminOnly,
        ["PUT /api/v1/admin/users/{id:guid}/quota"] = AccessPolicies.AdminOnly,
        ["POST /api/v1/admin/users/{id:guid}/disable"] = AccessPolicies.AdminOnly,
        ["POST /api/v1/admin/users/{id:guid}/enable"] = AccessPolicies.AdminOnly,
        ["POST /api/v1/admin/users/{id:guid}/password"] = AccessPolicies.AdminOnly,
        ["POST /api/v1/admin/users/{id:guid}/sign-out"] = AccessPolicies.AdminOnly,
        ["DELETE /api/v1/admin/users/{id:guid}"] = AccessPolicies.AdminOnly,
        ["GET /api/v1/admin/encryption"] = AccessPolicies.AdminOnly,
        ["PUT /api/v1/admin/encryption"] = AccessPolicies.AdminOnly,
        ["POST /api/v1/admin/new-key-warning/close"] = AccessPolicies.AdminOnly,
        ["GET /api/v1/admin/recovery-code"] = AccessPolicies.AdminOnly,
        ["POST /api/v1/admin/recovery-code"] = AccessPolicies.AdminOnly,
    };

    [Fact]
    public async Task EveryEndpoint_HasExactlyOneAccessLevel()
    {
        await using var server = new ApiTestServer();
        var problems = new List<string>();

        foreach (var (name, endpoint) in ApiEndpoints(server))
        {
            var authorize = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            var open = endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;
            if (open && authorize.Count == 0)
            {
                continue;
            }

            if (open || authorize.Count != 1 || !AccessPolicies.All.Contains(authorize[0].Policy ?? ""))
            {
                problems.Add($"{name}: allow-anonymous={open}, rules=[{string.Join(", ", authorize.Select(a => a.Policy ?? "(login only)"))}]");
            }
        }

        Assert.True(problems.Count == 0, "Not exactly one access level:\n" + string.Join("\n", problems));
    }

    [Fact]
    public async Task EveryEndpoint_IsInThePlansTable_WithTheRightLevel()
    {
        await using var server = new ApiTestServer();
        var actual = new Dictionary<string, string>();

        foreach (var (name, endpoint) in ApiEndpoints(server))
        {
            var authorize = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            actual[name] = endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null ? Open : authorize.FirstOrDefault()?.Policy ?? "(none)";
        }

        var differences = actual.Where(a => !Expected.TryGetValue(a.Key, out var level) || level != a.Value)
            .Select(a => $"{a.Key} is '{a.Value}' (table: '{(Expected.TryGetValue(a.Key, out var l) ? l : "not in the table")}')")
            .Concat(Expected.Keys.Except(actual.Keys).Select(k => $"{k} is in the table but not in the app"))
            .ToList();
        Assert.True(differences.Count == 0, "The endpoints and the table differ:\n" + string.Join("\n", differences));
    }

    /// <summary>The endpoints of the API as "METHOD pattern". The tus upload endpoint takes every method, so it is one line ("ANY").</summary>
    private static IEnumerable<(string Name, RouteEndpoint Endpoint)> ApiEndpoints(ApiTestServer server)
    {
        var endpoints = server.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
        foreach (var endpoint in endpoints.Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1", StringComparison.Ordinal) == true))
        {
            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["ANY"];
            foreach (var method in methods)
            {
                yield return ($"{method} {endpoint.RoutePattern.RawText!.TrimEnd('/')}", endpoint);
            }
        }
    }
}
