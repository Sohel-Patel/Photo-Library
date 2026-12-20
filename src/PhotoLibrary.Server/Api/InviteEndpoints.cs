using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using PhotoLibrary.Contracts.Devices;
using PhotoLibrary.Contracts.Invites;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Devices;
using PhotoLibrary.Server.Invites;

namespace PhotoLibrary.Server.Api;

/// <summary>Invites for new family members (task 4.6b).</summary>
internal static class InviteEndpoints
{
    /// <summary>
    /// <c>/admin/invites</c>: the admin makes, lists and cancels invites. The group rule of <c>/admin</c> (role Admin) applies,
    /// so a member or nobody gets 403 / 401.
    /// </summary>
    public static void MapAdmin(RouteGroupBuilder invites)
    {
        invites.MapPost("", CreateAsync); // the body is JSON (an empty object {} is fine): a request with no content at all is not matched by the route
        invites.MapGet("", ListAsync);
        invites.MapDelete("/{id:guid}", CancelAsync);
    }

    /// <summary>
    /// <c>/invites</c>: the phone has no login yet, so the one-time code is the proof. Too many tries get 429
    /// (see <see cref="AuthRateLimits"/>); peek and accept share one counter.
    /// </summary>
    public static void MapPublic(RouteGroupBuilder invites)
    {
        invites.MapPost("/peek", PeekAsync).AllowAnonymous().RequireRateLimiting(AuthRateLimits.InvitePolicy);
        invites.MapPost("/accept", AcceptAsync).AllowAnonymous().RequireRateLimiting(AuthRateLimits.InvitePolicy);
    }

    /// <summary>201 with the new invite (its QR text, the addresses, the end time), or 409 when no address a phone could use exists.</summary>
    private static async Task<Results<Created<InviteCreatedResponse>, ProblemHttpResult>> CreateAsync(
        HttpRequest request,
        ClaimsPrincipal user,
        InviteCreateRequest? body, // null only for the JSON text "null"
        PairingAddressPicker picker,
        InviteService invites,
        CancellationToken cancellationToken)
    {
        var choice = await picker.PickAsync(request.Scheme, request.Host, cancellationToken);
        if (choice.NoAddressReason is { } reason)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: reason);
        }

        var created = await invites.CreateAsync(
            Guid.Parse(user.FindFirstValue(AuthClaims.UserId)!),
            user.FindFirstValue(AuthClaims.UserName),
            body?.Label,
            choice.Addresses,
            cancellationToken);
        return TypedResults.Created($"/api/v1/admin/invites/{created.Id}", created);
    }

    private static async Task<Ok<IReadOnlyList<InviteListItem>>> ListAsync(InviteService invites, CancellationToken cancellationToken) =>
        TypedResults.Ok(await invites.ListAsync(cancellationToken));

    /// <summary>204 (also when the invite was already cancelled or over), 404 for an unknown id, 409 when a phone already used it.</summary>
    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> CancelAsync(
        Guid id, ClaimsPrincipal user, InviteService invites, CancellationToken cancellationToken)
    {
        var outcome = await invites.CancelAsync(id, user.FindFirstValue(AuthClaims.UserName), cancellationToken);
        return outcome switch
        {
            InviteService.CancelOutcome.NotFound => TypedResults.NotFound(),
            InviteService.CancelOutcome.AlreadyUsed =>
                TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: InviteService.MessageFor(InviteRefusal.AlreadyUsed)),
            _ => TypedResults.NoContent(),
        };
    }

    /// <summary>200 with the facts for the phone, or 401 with the reason in plain words (used, expired, cancelled, not valid). Changes nothing.</summary>
    private static async Task<Results<Ok<InvitePeekResponse>, ProblemHttpResult>> PeekAsync(
        InvitePeekRequest request, InviteService invites, CancellationToken cancellationToken)
    {
        var result = await invites.PeekAsync(request.Code, cancellationToken);
        return result.Response is { } response
            ? TypedResults.Ok(response)
            : TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized, title: InviteService.MessageFor(result.Refusal));
    }

    /// <summary>
    /// 200 with the tokens of the new member's phone, 400 with the field and the words (name or password; the invite stays
    /// unused), 401 with the invite's reason, or 429 when there were too many tries.
    /// </summary>
    private static async Task<Results<Ok<PairResponse>, ValidationProblem, ProblemHttpResult>> AcceptAsync(
        InviteAcceptRequest request, InviteService invites, CancellationToken cancellationToken)
    {
        var result = await invites.AcceptAsync(request, cancellationToken);
        if (result.Response is { } response)
        {
            return TypedResults.Ok(response);
        }

        return result.FieldErrors is { } errors
            ? TypedResults.ValidationProblem(errors)
            : TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized, title: InviteService.MessageFor(result.Refusal));
    }
}
