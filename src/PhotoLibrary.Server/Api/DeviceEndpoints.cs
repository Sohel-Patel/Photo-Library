using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using PhotoLibrary.Contracts.Devices;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Devices;

namespace PhotoLibrary.Server.Api;

internal static class DeviceEndpoints
{
    public static void Map(RouteGroupBuilder devices)
    {
        // A logged-in person makes a code for THEIR OWN phone: it always logs the phone in as the person who made it.
        devices.MapPost("/pairing-codes", CreateCodeAsync).RequireAuthorization(AccessPolicies.MemberOnly); // the admin has no phone to pair (403)
        devices.MapGet("/pairing-codes/{id:guid}", GetCodeAsync).RequireAuthorization(AccessPolicies.MemberOnly);
        devices.MapDelete("/pairing-codes/{id:guid}", CancelCodeAsync).RequireAuthorization(AccessPolicies.MemberOnly);

        // The phone has no login yet: the one-time code is the proof. Too many tries get 429 (see AuthRateLimits).
        devices.MapPost("/pair", PairAsync).AllowAnonymous().RequireRateLimiting(AuthRateLimits.PairPolicy);

        devices.MapDelete("/{id:guid}", LogOutDeviceAsync).RequireAuthorization(AccessPolicies.MemberOnly);
    }

    private static Guid UserIdOf(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(AuthClaims.UserId)!);

    /// <summary>
    /// 201 with the new code (its QR text, the addresses, the end time), or 409 when no address a phone could use exists.
    /// The address the page was opened with is read from the request's own scheme and host.
    /// </summary>
    private static async Task<Results<Created<PairingCodeResponse>, ProblemHttpResult>> CreateCodeAsync(
        HttpRequest request, ClaimsPrincipal user, PairingAddressPicker picker, PairingService pairing, CancellationToken cancellationToken)
    {
        var choice = await picker.PickAsync(request.Scheme, request.Host, cancellationToken);
        if (choice.NoAddressReason is { } reason)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: reason);
        }

        var created = await pairing.CreateAsync(UserIdOf(user), user.FindFirstValue(AuthClaims.UserName), choice.Addresses, cancellationToken);
        return TypedResults.Created($"/api/v1/devices/pairing-codes/{created.Id}", created);
    }

    /// <summary>200 with the state of one of my codes, or 404 (also for somebody else's code).</summary>
    private static async Task<Results<Ok<PairingCodeStatusResponse>, NotFound>> GetCodeAsync(
        Guid id, ClaimsPrincipal user, PairingService pairing, CancellationToken cancellationToken)
    {
        var status = await pairing.GetStatusAsync(UserIdOf(user), id, cancellationToken);
        return status is null ? TypedResults.NotFound() : TypedResults.Ok(status);
    }

    /// <summary>204 (also when the code was already used or over), or 404 for a code that is not mine.</summary>
    private static async Task<Results<NoContent, NotFound>> CancelCodeAsync(
        Guid id, ClaimsPrincipal user, PairingService pairing, CancellationToken cancellationToken) =>
        await pairing.CancelAsync(UserIdOf(user), id, cancellationToken) ? TypedResults.NoContent() : TypedResults.NotFound();

    /// <summary>200 with the tokens of the new device, 401 with the reason in plain words (used, expired, not valid), or 429 when there were too many tries.</summary>
    private static async Task<Results<Ok<PairResponse>, ProblemHttpResult>> PairAsync(
        PairRequest request, PairingService pairing, CancellationToken cancellationToken)
    {
        var result = await pairing.PairAsync(request, cancellationToken);
        return result.Response is { } response
            ? TypedResults.Ok(response)
            : TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized, title: PairingService.MessageFor(result.Refusal));
    }

    /// <summary>204: one of my devices is logged out ("That was not me"). 404 when it is not my device.</summary>
    private static async Task<Results<NoContent, NotFound>> LogOutDeviceAsync(
        Guid id, ClaimsPrincipal user, DeviceService devices, CancellationToken cancellationToken) =>
        await devices.LogOutAsync(UserIdOf(user), id, cancellationToken) ? TypedResults.NoContent() : TypedResults.NotFound();
}
