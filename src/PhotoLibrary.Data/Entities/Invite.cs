namespace PhotoLibrary.Data.Entities;

/// <summary>
/// An invite for a new family member (shown as a QR code on the admin's page). Only a hash of the code is stored,
/// so a copy of the database cannot be used to make an account. The invite works once, for a short time,
/// and can be cancelled. It always makes a normal member, never an admin.
/// </summary>
public class Invite
{
    /// <summary>The longest label the admin may write ("Mum").</summary>
    public const int MaxLabelLength = 40;

    public Guid Id { get; set; }

    /// <summary>The admin who made the invite.</summary>
    public Guid CreatedByUserId { get; set; }

    /// <summary>SHA-256 of the code, as 64 lowercase hex characters. Never the code itself.</summary>
    public string CodeHash { get; set; } = "";

    /// <summary>The admin's own note, such as "Mum". Optional.</summary>
    public string? Label { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }

    /// <summary>Set when a phone used the invite. Set by ONE database command, so only one phone can win.</summary>
    public DateTime? UsedAtUtc { get; set; }

    /// <summary>Set when the admin cancelled the invite.</summary>
    public DateTime? CancelledAtUtc { get; set; }

    /// <summary>The member the invite made (null until it is used, and again if that member is deleted).</summary>
    public Guid? UsedByUserId { get; set; }
}
