using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Data;

/// <summary>
/// The database of the photo library. The user tables (AspNetUsers, AspNetRoles, ...)
/// come from ASP.NET Core Identity; the rest are ours.
/// </summary>
public class PhotoLibraryDbContext(DbContextOptions<PhotoLibraryDbContext> options)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<ServerSetting> ServerSettings => Set<ServerSetting>();
    public DbSet<PairingCode> PairingCodes => Set<PairingCode>();
    public DbSet<DeletedFingerprint> DeletedFingerprints => Set<DeletedFingerprint>();
    public DbSet<Invite> Invites => Set<Invite>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder); // creates the Identity tables

        // Task 4.10: only the hash of the admin's recovery code (64 hex characters).
        builder.Entity<AppUser>().Property(u => u.RecoveryCodeHash).HasMaxLength(64);

        builder.Entity<Asset>(asset =>
        {
            asset.Property(a => a.Sha256).HasMaxLength(64);
            asset.Property(a => a.OriginalFileName).HasMaxLength(255);
            asset.Property(a => a.RelativePath).HasMaxLength(1024);
            asset.Property(a => a.MimeType).HasMaxLength(100);
            asset.Property(a => a.CameraModel).HasMaxLength(200);
            asset.Property(a => a.ThumbError).HasMaxLength(Asset.MaxThumbErrorLength);

            // Enums are saved as text ("Photo", not 0): easy to read, and safe if the enum order changes.
            asset.Property(a => a.Type).HasConversion<string>().HasMaxLength(20);
            asset.Property(a => a.TakenAtSource).HasConversion<string>().HasMaxLength(20);
            asset.Property(a => a.ThumbStatus).HasConversion<string>().HasMaxLength(20);

            // The duplicate check: the same file can exist only once per user.
            asset.HasIndex(a => new { a.OwnerId, a.Sha256 }).IsUnique();
            // The timeline: one user's photos, newest first.
            asset.HasIndex(a => new { a.OwnerId, a.TakenAtUtc }).IsDescending(false, true);
            // Finding items in the trash.
            asset.HasIndex(a => a.DeletedAtUtc);
            // The timeline buckets and pages: one user's photos, not in the trash, in one (local) month.
            asset.HasIndex(a => new { a.OwnerId, a.DeletedAtUtc, a.TakenAtLocal });
            // The thumbnail job: waiting photos, oldest upload first. Without it, the job reads the whole table.
            asset.HasIndex(a => new { a.ThumbStatus, a.Type, a.UploadedAtUtc });
            // The trash purge: rows whose "delete forever" has begun. Almost always none, so this stays tiny.
            asset.HasIndex(a => a.PurgeRequestedAtUtc);
            // The trash purge asks "does another row use this file?" before it deletes one. Not unique on purpose:
            // the purge must keep working (and keep the file) even if two rows ever point at the same file.
            asset.HasIndex(a => a.RelativePath);

            // Restrict: a user who still has photos cannot be deleted by accident.
            asset.HasOne<AppUser>().WithMany().HasForeignKey(a => a.OwnerId).OnDelete(DeleteBehavior.Restrict);
            // If a phone is removed, its photos stay; they just forget which phone sent them.
            asset.HasOne<Device>().WithMany().HasForeignKey(a => a.SourceDeviceId).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<Device>(device =>
        {
            device.Property(d => d.Name).HasMaxLength(100);
            device.HasOne<AppUser>().WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<RefreshToken>(token =>
        {
            token.Property(t => t.TokenHash).HasMaxLength(128);
            token.HasIndex(t => t.TokenHash).IsUnique();
            token.HasOne<Device>().WithMany().HasForeignKey(t => t.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<PairingCode>(code =>
        {
            code.Property(c => c.CodeHash).HasMaxLength(64);
            code.HasIndex(c => c.CodeHash).IsUnique();
            // "My live codes": cancelling the older ones when a new one is made.
            code.HasIndex(c => new { c.UserId, c.UsedAtUtc, c.CancelledAtUtc });
            // Removing a user removes their codes. A removed device only forgets which code made it.
            code.HasOne<AppUser>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
            code.HasOne<Device>().WithMany().HasForeignKey(c => c.DeviceId).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<DeletedFingerprint>(fingerprint =>
        {
            // One fingerprint per user. This key is also the index that "check" uses.
            fingerprint.HasKey(f => new { f.OwnerId, f.Sha256 });
            fingerprint.Property(f => f.Sha256).HasMaxLength(64);
            // Removing a user removes their fingerprints too.
            fingerprint.HasOne<AppUser>().WithMany().HasForeignKey(f => f.OwnerId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Invite>(invite =>
        {
            invite.Property(i => i.CodeHash).HasMaxLength(64);
            invite.HasIndex(i => i.CodeHash).IsUnique();
            invite.Property(i => i.Label).HasMaxLength(Invite.MaxLabelLength);
            // Old invites are removed by their end time when a new one is made.
            invite.HasIndex(i => i.ExpiresAtUtc);
            // CreatedByUserId and UsedByUserId are plain columns, not foreign keys: an invite is a record of what
            // happened, so it must survive when a member is deleted (the service then clears UsedByUserId).
        });

        builder.Entity<ServerSetting>(setting =>
        {
            setting.HasKey(s => s.Key);
            setting.Property(s => s.Key).HasMaxLength(100);
        });
    }
}
