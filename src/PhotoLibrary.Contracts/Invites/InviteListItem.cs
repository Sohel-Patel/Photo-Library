namespace PhotoLibrary.Contracts.Invites;

/// <summary>The states an invite can be in.</summary>
public static class InviteStates
{
    /// <summary>Made, not used yet, not expired, not cancelled.</summary>
    public const string Waiting = "Waiting";

    /// <summary>A phone used it and a member was made.</summary>
    public const string Used = "Used";

    /// <summary>Not used and the time is over.</summary>
    public const string Expired = "Expired";

    /// <summary>Not used and cancelled by the admin.</summary>
    public const string Cancelled = "Cancelled";
}

/// <summary>One row of <c>GET /api/v1/admin/invites</c>. Never the code.</summary>
/// <param name="State">One of <see cref="InviteStates"/>.</param>
/// <param name="UsedByUserName">The member the invite made (only when used, and only while that member still exists).</param>
public sealed record InviteListItem(
    Guid Id,
    string? Label,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    string State,
    string? UsedByUserName);
