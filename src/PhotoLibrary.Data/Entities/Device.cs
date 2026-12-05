namespace PhotoLibrary.Data.Entities;

/// <summary>A phone (or other client) paired with a user's account.</summary>
public class Device
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Name { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? LastSyncUtc { get; set; }
}
