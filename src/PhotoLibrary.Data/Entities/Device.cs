namespace PhotoLibrary.Data.Entities;

/// <summary>A phone (or other client) paired with a user's account.</summary>
public class Device
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Name { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? LastSyncUtc { get; set; }

    /// <summary>
    /// The last time this device logged in, paired, or refreshed its login. A phone refreshes about every 12 minutes
    /// while the app is open, so this is "last seen". (<see cref="LastSyncUtc"/> stays unused.)
    /// </summary>
    public DateTime? LastSeenUtc { get; set; }
}
