using System.ComponentModel.DataAnnotations;

namespace PhotoLibrary.Contracts.Invites;

/// <summary>Body of <c>POST /api/v1/admin/invites</c>.</summary>
public sealed class InviteCreateRequest
{
    /// <summary>The longest label the admin may write. The same number as <c>Invite.MaxLabelLength</c> in the database project.</summary>
    public const int MaxLabelLength = 40;

    /// <summary>The admin's own note, such as "Mum". Optional.</summary>
    [MaxLength(MaxLabelLength)]
    public string? Label { get; init; }
}
