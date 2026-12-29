using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Backup.Scanning;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Tests.Scanning;

public class ScanRulesTests
{
    private static readonly PhoneItem Listed = new("1", "a.jpg", "image/jpeg", 100, 5_000, 7, false);

    private static BackupItemInfo Row(long size = 100, long modified = 5_000, long? generation = 7, string name = "a.jpg", string mime = "image/jpeg") =>
        new("1", name, mime, size, modified, generation, null, null, null, null, BackupItemState.New, null, null, null, null, 0, 0, null,
            DateTimeOffset.UnixEpoch, null, false, null);

    [Fact]
    public void ItemNotInTheListYet_IsNew() => Assert.Equal(ScanChange.New, ScanRules.Compare(null, Listed));

    [Fact]
    public void SameFacts_AreUnchanged() => Assert.Equal(ScanChange.Unchanged, ScanRules.Compare(Row(), Listed));

    [Theory]
    [InlineData(99L, 5_000L, 7L)]   // other size
    [InlineData(100L, 5_001L, 7L)]  // other modified date
    [InlineData(100L, 5_000L, 8L)]  // other generation
    [InlineData(100L, 5_000L, null)] // generation gone
    public void ChangedSizeDateOrGeneration_IsChanged(long size, long modified, long? generation)
    {
        Assert.Equal(ScanChange.Changed, ScanRules.Compare(Row(size, modified, generation), Listed));
    }

    [Fact]
    public void BackedUpPhoto_WithOnlyANewGeneration_KeepsItsState_OnlyOutsideTheChoice()
    {
        var backedUp = Row(generation: 6) with { State = BackupItemState.Confirmed }; // Android gives a new generation when a photo is moved

        Assert.Equal(ScanChange.Renamed, ScanRules.Compare(backedUp, Listed, inChoice: false));
        Assert.Equal(ScanChange.Changed, ScanRules.Compare(backedUp, Listed, inChoice: true)); // as always: read again, ask the server
        Assert.Equal(ScanChange.Changed, ScanRules.Compare(backedUp with { SizeBytes = 99 }, Listed, inChoice: false)); // really another file
        Assert.Equal(ScanChange.Changed, ScanRules.Compare(backedUp with { State = BackupItemState.Hashed }, Listed, inChoice: false));
    }

    [Fact]
    public void OnlyANewNameOrType_IsRenamed()
    {
        Assert.Equal(ScanChange.Renamed, ScanRules.Compare(Row(name: "old.jpg"), Listed));
        Assert.Equal(ScanChange.Renamed, ScanRules.Compare(Row(mime: "image/png"), Listed));
    }
}
