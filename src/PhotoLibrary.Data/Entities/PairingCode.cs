namespace PhotoLibrary.Data.Entities;

/// <summary>
/// A one-time code that logs a phone in without a password (shown as a QR code on the web page).
/// Only a hash of the code is stored, so a copy of the database cannot be used to pair a phone.
/// The code works once, for a short time, and only for the person who made it.
/// </summary>
public class PairingCode
{
    public Guid Id { get; set; }

    /// <summary>The person who made the code. The phone that uses it is logged in as this person.</summary>
    public Guid UserId { get; set; }

    /// <summary>SHA-256 of the code, as 64 lowercase hex characters. Never the code itself.</summary>
    public string CodeHash { get; set; } = "";

    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }

    /// <summary>Set when a phone used the code. Set by ONE database command, so only one phone can win.</summary>
    public DateTime? UsedAtUtc { get; set; }

    /// <summary>Set when the person made a newer code, left the page or cancelled it.</summary>
    public DateTime? CancelledAtUtc { get; set; }

    /// <summary>The device the code made (null until it is used).</summary>
    public Guid? DeviceId { get; set; }
}
