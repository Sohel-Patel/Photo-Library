namespace PhotoLibrary.Data.Entities;

/// <summary>
/// A login session for one device. Only a hash of the token is stored, so a copy of the
/// database cannot be used to log in. Set <see cref="RevokedUtc"/> to log a lost phone out.
/// </summary>
public class RefreshToken
{
    public Guid Id { get; set; }
    public Guid DeviceId { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? RevokedUtc { get; set; }
}
