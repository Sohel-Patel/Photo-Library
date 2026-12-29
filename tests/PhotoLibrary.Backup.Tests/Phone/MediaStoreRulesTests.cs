using PhotoLibrary.Backup.Phone;

namespace PhotoLibrary.Backup.Tests.Phone;

/// <summary>Task 3.8b: the rules behind Android's photo list (the item id, one row as an item, the columns), without a phone.</summary>
public sealed class MediaStoreRulesTests
{
    [Fact]
    public void TheItemId_IsTheVolumeAndMediaStoresId_AndReadsBack()
    {
        var id = MediaStoreRules.ItemId("external_primary", 1234);

        Assert.Equal("external_primary/1234", id);
        Assert.True(MediaStoreRules.TryParseItemId(id, out var volume, out var number));
        Assert.Equal("external_primary", volume);
        Assert.Equal(1234, number);
    }

    [Fact]
    public void AnSdCardVolume_HasItsOwnIds()
    {
        Assert.NotEqual(MediaStoreRules.ItemId("external_primary", 5), MediaStoreRules.ItemId("1A2B-3C4D", 5));
        Assert.True(MediaStoreRules.TryParseItemId("1A2B-3C4D/5", out var volume, out _));
        Assert.Equal("1A2B-3C4D", volume);
    }

    [Theory]
    [InlineData("")]
    [InlineData("noslash")]
    [InlineData("/12")]
    [InlineData("volume/")]
    [InlineData("volume/abc")]
    [InlineData("volume/-3")]
    [InlineData("vol/ume/12")]
    [InlineData("../etc/12")]
    public void ADamagedItemId_IsRefused(string text)
    {
        Assert.False(MediaStoreRules.TryParseItemId(text, out _, out _));
    }

    [Fact]
    public void ARow_BecomesAnItem_WithTheDateInMilliseconds()
    {
        var item = MediaStoreRules.ToItem("external_primary", 7, "IMG_0001.jpg", "image/jpeg", 2048, modifiedSeconds: 1_700_000_000, dateTakenMs: 1_699_999_000_123, generation: 42, isPending: false);

        Assert.Equal("external_primary/7", item.Id);
        Assert.Equal("IMG_0001.jpg", item.FileName);
        Assert.Equal("image/jpeg", item.MimeType);
        Assert.Equal(2048, item.SizeBytes);
        Assert.Equal(1_700_000_000_000, item.ModifiedUnixMs); // seconds in MediaStore, milliseconds here
        Assert.Equal(1_699_999_000_123, item.TakenUnixMs);
        Assert.Equal(42, item.Generation);
        Assert.False(item.IsPending);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    [InlineData(-5L)]
    public void ADateTakenThatIsMissingOrZero_IsNotSent(long? taken)
    {
        var item = MediaStoreRules.ToItem("v", 1, "a.jpg", "image/jpeg", 1, 1, taken, null, false);

        Assert.Null(item.TakenUnixMs);
    }

    [Fact]
    public void AMissingNameOrType_GetsAnHonestFallback()
    {
        var item = MediaStoreRules.ToItem("v", 9, null, "", 1, 1, null, null, true);

        Assert.Equal("item-9", item.FileName);
        Assert.Equal(MediaStoreRules.UnknownMimeType, item.MimeType);
        Assert.True(item.IsPending);
    }

    [Fact]
    public void AnItemOnAnOldAndroid_HasNoGeneration()
    {
        Assert.Null(MediaStoreRules.ToItem("v", 1, "a.jpg", "image/jpeg", 1, 1, null, generation: null, false).Generation);
    }

    [Fact]
    public void TheGenerationColumn_IsAskedForOnlyFromAndroid11()
    {
        Assert.DoesNotContain("generation_modified", MediaStoreRules.Columns(29)); // asking for it on Android 10 would fail the whole query
        Assert.Contains("generation_modified", MediaStoreRules.Columns(30));
        Assert.Contains("is_pending", MediaStoreRules.Columns(29));
        Assert.Contains("datetaken", MediaStoreRules.Columns(29));
    }

    [Theory]
    [InlineData(29)]
    [InlineData(30)]
    [InlineData(36)]
    public void Columns_HaveTheFolder_OnEveryAndroidVersion(int apiLevel)
    {
        Assert.Contains("relative_path", MediaStoreRules.Columns(apiLevel));
        Assert.Contains("bucket_display_name", MediaStoreRules.Columns(apiLevel));
    }

    [Fact]
    public void Row_KeepsFolderAndAlbum()
    {
        var item = MediaStoreRules.ToItem("v", 1, "a.jpg", "image/jpeg", 1, 1, null, null, false, "DCIM/Camera/", "Camera");

        Assert.Equal("DCIM/Camera/", item.Folder);
        Assert.Equal("Camera", item.Bucket);
    }
}
