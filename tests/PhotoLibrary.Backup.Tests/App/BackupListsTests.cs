using System.Globalization;

using Microsoft.Extensions.Time.Testing;

using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Tests.App;

/// <summary>Task 3.8d: the three list pages of the Backup tab: addresses, words and one row per phone item (plain C#).</summary>
public sealed class BackupListsTests
{
    private static readonly FakeTimeProvider Time = new(new DateTimeOffset(2026, 12, 11, 16, 0, 0, TimeSpan.Zero)); // the phone's time zone is UTC
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-GB");
    private static readonly DateTimeOffset Taken = new(2025, 12, 5, 9, 30, 0, TimeSpan.Zero);

    private static BackupItemInfo Item(
        BackupItemState state, NotAcceptedReason? reason = null, string name = "IMG_2041.jpg", long size = 3_400_000, string? sha = "abc", string? problem = null, int tries = 0,
        long? takenMs = null, long modifiedMs = 0) =>
        new(
            "external_primary/42", name, "image/jpeg", size, modifiedMs, null, sha, null, null, null,
            state, reason, null, null, null, 0, tries, problem, Taken, null, false, null, takenMs);

    private static BackupListRow RowOf(BackupItemInfo item, long? max = null) => BackupLists.Row(item, max, Time, Culture);

    // ---------------------------------------------------------------- addresses and states

    [Theory]
    [InlineData(BackupListKind.DeletedOnServer, "backup/deleted", "deleted")]
    [InlineData(BackupListKind.NotAccepted, "backup/not-accepted", "not-accepted")]
    [InlineData(BackupListKind.TooBig, "backup/too-big", "too-big")]
    public void EachList_HasItsOwnAddress_AndTheAddressFindsTheListAgain(BackupListKind kind, string route, string lastPart)
    {
        Assert.Equal(route, BackupLists.Route(kind));
        Assert.Equal(kind, BackupLists.KindFor(lastPart));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("whatever")]
    public void AnUnknownAddress_IsNoList(string? lastPart)
    {
        Assert.Equal(BackupListKind.None, BackupLists.KindFor(lastPart));
    }

    [Fact]
    public void EachList_ShowsTheItemsOfItsOwnState()
    {
        Assert.Equal(BackupItemState.DeletedOnServer, BackupLists.StateOf(BackupListKind.DeletedOnServer));
        Assert.Equal(BackupItemState.NotAccepted, BackupLists.StateOf(BackupListKind.NotAccepted));
        Assert.Equal(BackupItemState.TooBig, BackupLists.StateOf(BackupListKind.TooBig));
        Assert.Throws<ArgumentOutOfRangeException>(() => BackupLists.StateOf(BackupListKind.None));
    }

    [Fact]
    public void TheCountsOfTheMainCard_OpenTheSameListsAsTheirTitles()
    {
        Assert.Equal(BackupTexts.CountDeletedOnServer, BackupLists.Title(BackupListKind.DeletedOnServer));
        Assert.Equal(BackupTexts.CountNotAccepted, BackupLists.Title(BackupListKind.NotAccepted));
        Assert.Equal(BackupTexts.CountTooBig, BackupLists.Title(BackupListKind.TooBig));
    }

    [Fact]
    public void EveryList_HasAnIntroAndAnEmptyText_WithNoErrorWords()
    {
        foreach (var kind in new[] { BackupListKind.DeletedOnServer, BackupListKind.NotAccepted, BackupListKind.TooBig })
        {
            Assert.False(string.IsNullOrWhiteSpace(BackupLists.Intro(kind)));
            Assert.False(string.IsNullOrWhiteSpace(BackupLists.Empty(kind)));
            Assert.DoesNotContain("error", BackupLists.Intro(kind) + BackupLists.Empty(kind), StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---------------------------------------------------------------- rows

    [Fact]
    public void ARow_ShowsTheName_TheDateTaken_AndTheSize()
    {
        var row = RowOf(Item(BackupItemState.DeletedOnServer, takenMs: Taken.ToUnixTimeMilliseconds(), modifiedMs: 1_700_000_000_000));

        Assert.Equal("IMG_2041.jpg", row.Name);
        Assert.Equal("5 Dec 2025 · 3.2 MB", row.Detail);
    }

    [Fact]
    public void ARowWithoutADateTaken_ShowsTheModifiedDate()
    {
        var row = RowOf(Item(BackupItemState.TooBig, modifiedMs: new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero).ToUnixTimeMilliseconds()));

        Assert.Equal("2 Jan 2024 · 3.2 MB", row.Detail);
    }

    [Fact]
    public void ARowWithNoDateAtAll_ShowsOnlyTheSize()
    {
        Assert.Equal("3.2 MB", RowOf(Item(BackupItemState.TooBig)).Detail);
    }

    [Fact]
    public void ADeletedItem_CanBeBackedUpAgain_OnlyWhenItHasAFingerprint()
    {
        Assert.True(RowOf(Item(BackupItemState.DeletedOnServer, sha: "abc")).CanBackUpAgain);
        Assert.False(RowOf(Item(BackupItemState.DeletedOnServer, sha: null)).CanBackUpAgain);
        Assert.False(RowOf(Item(BackupItemState.TooBig)).CanBackUpAgain);
    }

    [Fact]
    public void ARefusedItem_CanBeTriedAgain_ButAnItemOfAKindTheServerDoesNotKeepCannot()
    {
        Assert.True(RowOf(Item(BackupItemState.NotAccepted, NotAcceptedReason.Refused, tries: 3)).CanTryAgain);
        Assert.False(RowOf(Item(BackupItemState.NotAccepted, NotAcceptedReason.Type)).CanTryAgain);
        Assert.False(RowOf(Item(BackupItemState.TooBig)).CanTryAgain);
    }

    [Fact]
    public void AKindTheServerDoesNotKeep_SaysSo_WithTheType()
    {
        var item = Item(BackupItemState.NotAccepted, NotAcceptedReason.Type) with { MimeType = "application/pdf" };

        Assert.Equal("Your server does not keep this kind of file (application/pdf).", RowOf(item).Explain);
    }

    [Fact]
    public void ARefusedItem_SaysHowOftenAndWhy()
    {
        var item = Item(BackupItemState.NotAccepted, NotAcceptedReason.Refused, tries: 3, problem: "The file is damaged.");

        Assert.Equal("Your server refused this file 3 times. The file is damaged.", RowOf(item).Explain);
    }

    [Fact]
    public void ARefusedItemWithoutAReason_SaysOnlyHowOften()
    {
        Assert.Equal("Your server refused this file 3 times.", RowOf(Item(BackupItemState.NotAccepted, NotAcceptedReason.Refused, tries: 3)).Explain);
    }

    [Fact]
    public void ATooBigItem_NamesTheServersLimit_WhenItIsKnown()
    {
        var item = Item(BackupItemState.TooBig, size: 25L * 1024 * 1024);

        Assert.Equal("Your server accepts files up to 20 MB.", RowOf(item, max: 20L * 1024 * 1024).Explain);
        Assert.Equal("Bigger than your server accepts.", RowOf(item, max: null).Explain);
    }

    [Fact]
    public void ATooBigItemAndTheLimit_NeverLookEqual_WhenTheyDiffer()
    {
        // The gate's file: 4,097 MB against a limit of 4,096 MB. Both would read "4 GB", so the exact megabytes are shown.
        var row = RowOf(Item(BackupItemState.TooBig, size: 4097L * 1024 * 1024), max: 4096L * 1024 * 1024);

        Assert.EndsWith("4,097 MB", row.Detail);
        Assert.Equal("Your server accepts files up to 4,096 MB.", row.Explain);
    }

    [Fact]
    public void ATooBigItemFarAboveTheLimit_KeepsTheShortGigabyteWords()
    {
        var row = RowOf(Item(BackupItemState.TooBig, size: 9L * 1024 * 1024 * 1024), max: 4096L * 1024 * 1024);

        Assert.EndsWith("9 GB", row.Detail);
        Assert.Equal("Your server accepts files up to 4 GB.", row.Explain);
    }

    [Theory]
    [InlineData(4097L * 1024 * 1024, 4096L * 1024 * 1024, "4,097 MB")]
    [InlineData(4096L * 1024 * 1024, 4097L * 1024 * 1024, "4,096 MB")]
    [InlineData(9L * 1024 * 1024 * 1024, 4096L * 1024 * 1024, "9 GB")]
    [InlineData(25L * 1024 * 1024, 20L * 1024 * 1024, "25 MB")]
    [InlineData(4096L * 1024 * 1024, 4096L * 1024 * 1024, "4 GB")]
    public void SizeNextTo_ShowsExactMegabytes_OnlyWhenTheTwoWouldLookTheSame(long bytes, long other, string expected) =>
        Assert.Equal(expected, BackupTexts.SizeNextTo(bytes, other));

    [Fact]
    public void ADeletedItem_NeedsNoExplanationOfItsOwn()
    {
        Assert.Null(RowOf(Item(BackupItemState.DeletedOnServer)).Explain);
    }

    // ---------------------------------------------------------------- the words of the buttons

    [Fact]
    public void ShowMore_SaysHowManyComeAndHowManyAreLeft()
    {
        Assert.Equal("Show 100 more (1,250 left)", BackupLists.ShowMore(1250));
        Assert.Equal("Show 7 more (7 left)", BackupLists.ShowMore(7));
    }

    [Fact]
    public void BackUpAgain_AsksInTheSingularAndThePlural()
    {
        Assert.Equal("Back up this item again?", BackupLists.BackUpAgainTitle(1));
        Assert.Equal("Back up these items again?", BackupLists.BackUpAgainTitle(3));
        Assert.Contains("deleted it forever", BackupTexts.BackUpAgainQuestion(1), StringComparison.Ordinal);
    }

    [Fact]
    public void TheWifiSetting_HasItsWords_AndNothingIsRed()
    {
        Assert.Equal("Wi-Fi only", BackupTexts.WifiOnlyOption);
        Assert.Equal("Wi-Fi and mobile data", BackupTexts.WifiAndMobileOption);
        Assert.Contains("mobile data", BackupTexts.WifiOnlyHint, StringComparison.Ordinal);
    }
}
