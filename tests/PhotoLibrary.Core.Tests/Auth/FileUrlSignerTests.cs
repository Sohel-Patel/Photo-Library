using System.Security.Cryptography;
using PhotoLibrary.Core.Auth;

namespace PhotoLibrary.Core.Tests.Auth;

/// <summary>Signatures of file links (task 2.1b).</summary>
public class FileUrlSignerTests
{
    private static readonly byte[] Key = FileUrlSigner.DeriveKey(RandomNumberGenerator.GetBytes(64));

    // A fixed "now" and a link that expires one hour later.
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static readonly FileUrlClaim Claim = new(
        FileUrlKind.Small,
        AssetId: Guid.NewGuid(),
        OwnerId: Guid.NewGuid(),
        Version: 1,
        ExpiresAtUnix: Now.AddHours(1).ToUnixTimeSeconds());

    // ----- The sign-out epoch (task 4.6d) -----

    [Fact]
    public void A_link_made_before_a_sign_out_is_no_longer_valid()
    {
        var oldLink = FileUrlSigner.Sign(Key, Claim); // epoch 0: before any sign-out

        var afterSignOut = Claim with { Epoch = 638000000000000000 };

        Assert.False(FileUrlSigner.IsValid(Key, afterSignOut, oldLink, Now));
    }

    [Fact]
    public void A_link_made_after_a_sign_out_is_valid_for_that_epoch_only()
    {
        var afterSignOut = Claim with { Epoch = 638000000000000000 };
        var newLink = FileUrlSigner.Sign(Key, afterSignOut);

        Assert.True(FileUrlSigner.IsValid(Key, afterSignOut, newLink, Now));
        Assert.False(FileUrlSigner.IsValid(Key, Claim, newLink, Now));
    }

    // ----- Signing and checking -----

    [Fact]
    public void Same_link_details_give_the_same_signature()
    {
        Assert.Equal(FileUrlSigner.Sign(Key, Claim), FileUrlSigner.Sign(Key, Claim));
    }

    [Fact]
    public void Signature_is_short_and_safe_to_put_in_a_URL()
    {
        var signature = FileUrlSigner.Sign(Key, Claim);

        Assert.Equal(43, signature.Length); // 32 bytes
        Assert.Matches("^[A-Za-z0-9_-]+$", signature);
    }

    [Fact]
    public void Signature_is_valid_for_the_link_it_was_made_for()
    {
        var signature = FileUrlSigner.Sign(Key, Claim);

        Assert.True(FileUrlSigner.IsValid(Key, Claim, signature, Now));
    }

    [Fact]
    public void Other_asset_id_makes_the_signature_invalid()
    {
        var signature = FileUrlSigner.Sign(Key, Claim);

        Assert.False(FileUrlSigner.IsValid(Key, Claim with { AssetId = Guid.NewGuid() }, signature, Now));
    }

    [Fact]
    public void Other_owner_makes_the_signature_invalid()
    {
        var signature = FileUrlSigner.Sign(Key, Claim);

        Assert.False(FileUrlSigner.IsValid(Key, Claim with { OwnerId = Guid.NewGuid() }, signature, Now));
    }

    [Theory]
    [InlineData(FileUrlKind.Preview)]
    [InlineData(FileUrlKind.Original)]
    public void Other_kind_makes_the_signature_invalid(FileUrlKind otherKind)
    {
        var signature = FileUrlSigner.Sign(Key, Claim); // made for the small thumbnail

        Assert.False(FileUrlSigner.IsValid(Key, Claim with { Kind = otherKind }, signature, Now));
    }

    [Fact]
    public void Other_version_makes_the_signature_invalid()
    {
        var signature = FileUrlSigner.Sign(Key, Claim);

        Assert.False(FileUrlSigner.IsValid(Key, Claim with { Version = 2 }, signature, Now));
    }

    [Fact]
    public void Changed_expiry_makes_the_signature_invalid()
    {
        var signature = FileUrlSigner.Sign(Key, Claim);
        var longer = Claim with { ExpiresAtUnix = Claim.ExpiresAtUnix + 3600 }; // someone tries to make it last longer

        Assert.False(FileUrlSigner.IsValid(Key, longer, signature, Now));
    }

    [Fact]
    public void Signature_from_another_key_is_invalid()
    {
        var otherKey = FileUrlSigner.DeriveKey(RandomNumberGenerator.GetBytes(64)); // another server
        var signature = FileUrlSigner.Sign(otherKey, Claim);

        Assert.False(FileUrlSigner.IsValid(Key, Claim, signature, Now));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("not a signature at all, with spaces and %&?")]
    public void Empty_or_broken_signature_is_invalid(string? signature)
    {
        Assert.False(FileUrlSigner.IsValid(Key, Claim, signature, Now));
    }

    [Fact]
    public void Signature_with_one_character_changed_is_invalid()
    {
        var signature = FileUrlSigner.Sign(Key, Claim);
        var changed = (signature[0] == 'A' ? 'B' : 'A') + signature[1..];

        Assert.False(FileUrlSigner.IsValid(Key, Claim, changed, Now));
    }

    // ----- Expiry -----

    [Fact]
    public void Link_works_until_one_second_before_its_expiry()
    {
        var signature = FileUrlSigner.Sign(Key, Claim);
        var lastSecond = DateTimeOffset.FromUnixTimeSeconds(Claim.ExpiresAtUnix - 1);

        Assert.True(FileUrlSigner.IsValid(Key, Claim, signature, lastSecond));
    }

    [Fact]
    public void Link_at_or_after_its_expiry_is_invalid()
    {
        var signature = FileUrlSigner.Sign(Key, Claim);
        var expiry = DateTimeOffset.FromUnixTimeSeconds(Claim.ExpiresAtUnix);

        Assert.False(FileUrlSigner.IsValid(Key, Claim, signature, expiry));
        Assert.False(FileUrlSigner.IsValid(Key, Claim, signature, expiry.AddDays(1)));
    }

    // ----- Time blocks -----

    [Fact]
    public void Expiry_is_the_same_inside_one_time_block()
    {
        var lifetime = TimeSpan.FromHours(168); // 7 days
        var blockStart = DateTimeOffset.FromUnixTimeSeconds(FileUrlSigner.ExpiryFor(Now, lifetime)) - 2 * lifetime;

        var first = FileUrlSigner.ExpiryFor(blockStart, lifetime);
        var last = FileUrlSigner.ExpiryFor(blockStart + lifetime - TimeSpan.FromSeconds(1), lifetime);

        Assert.Equal(first, last); // same expiry, so the same link, for the whole 7 days
    }

    [Fact]
    public void Expiry_moves_on_in_the_next_time_block()
    {
        var lifetime = TimeSpan.FromHours(6);

        var thisBlock = FileUrlSigner.ExpiryFor(Now, lifetime);
        var nextBlock = FileUrlSigner.ExpiryFor(Now + lifetime, lifetime);

        Assert.Equal(thisBlock + (long)lifetime.TotalSeconds, nextBlock);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(168)]
    public void Link_works_at_least_the_lifetime_and_at_most_twice(int hours)
    {
        var lifetime = TimeSpan.FromHours(hours);

        // Try many moments spread over two blocks, including the very start and end of a block.
        for (var minute = 0; minute <= 2 * hours * 60; minute += 7)
        {
            var now = Now.AddMinutes(minute);
            var timeLeft = DateTimeOffset.FromUnixTimeSeconds(FileUrlSigner.ExpiryFor(now, lifetime)) - now;

            Assert.InRange(timeLeft, lifetime, 2 * lifetime);
        }
    }

    // ----- The key -----

    [Fact]
    public void Derived_key_is_not_the_server_key()
    {
        var serverKey = RandomNumberGenerator.GetBytes(64);

        var key = FileUrlSigner.DeriveKey(serverKey);

        Assert.Equal(FileUrlSigner.KeySizeBytes, key.Length);
        Assert.False(serverKey.AsSpan(0, key.Length).SequenceEqual(key));
    }

    [Fact]
    public void Same_server_key_always_gives_the_same_link_key()
    {
        // So links stay valid after a restart (the server key is loaded from the same file).
        var serverKey = RandomNumberGenerator.GetBytes(64);

        Assert.Equal(FileUrlSigner.DeriveKey(serverKey), FileUrlSigner.DeriveKey(serverKey));
    }
}
