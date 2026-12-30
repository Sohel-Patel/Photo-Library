using PhotoLibrary.Contracts.Server;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Task 5.5: what "Your storage" says on the phone's Settings tab, for every case.</summary>
public sealed class StorageViewTests
{
    private const long Mb = 1024L * 1024;
    private const long Gb = 1024 * Mb;

    private static StorageView View(long used, long? quota, long? room = null, string limitedBy = "YourQuota", bool accepted = true) =>
        StorageView.From(new ServerStatusResponse(
            room ?? Math.Max(0, (quota ?? 500 * Gb) - used), limitedBy, accepted, accepted ? null : "The server's own words",
            used, quota, 4096 * Mb, 500, ["image/jpeg"]));

    [Fact]
    public void WithALimit_ShowsTheBar_TheUsedPartAndTheFreePart()
    {
        var view = View(30 * Gb, 65 * Gb);

        Assert.Equal(46, view.BarPercent);
        Assert.False(view.BarWarning);
        Assert.Equal("30 GB of 65 GB used", view.Used);
        Assert.Equal("35 GB free", view.Free);
        Assert.Null(view.NoLimit);
        Assert.Null(view.Warning);
        Assert.Null(view.ServerNote);
        Assert.Equal("Largest file: 4,096 MB", view.LargestFile);
    }

    [Fact]
    public void WithoutALimit_ThereIsNoBar_OnlyTheUsedPart()
    {
        var view = View(30 * Gb, quota: null, room: 200 * Gb, limitedBy: "Disk");

        Assert.Null(view.BarPercent);
        Assert.Equal("30 GB used", view.Used);
        Assert.Equal("No limit", view.NoLimit);
        Assert.Null(view.Free);
        Assert.Null(view.Warning);
        Assert.Null(view.ServerNote);
    }

    [Theory]
    [InlineData(89_999, false)]
    [InlineData(90_000, true)]
    [InlineData(99_999, true)]
    public void FromNinetyPercent_TheBarWarns_AndSaysAlmostFull(long usedMb, bool warns)
    {
        var view = View(usedMb * Mb, 100_000 * Mb);

        Assert.Equal(warns, view.BarWarning);
        Assert.Equal(warns ? "Your storage is almost full." : null, view.Warning);
        Assert.True(view.BarPercent < 100); // not full yet, so the bar is not drawn full
    }

    [Theory]
    [InlineData(65)]
    [InlineData(70)] // the admin made the limit smaller than what is already stored
    public void Full_OrOverTheLimit_ShowsAFullBar_AndSaysNothingCanBeBackedUp(long usedGb)
    {
        var view = View(usedGb * Gb, 65 * Gb, room: 0, accepted: false);

        Assert.Equal(100, view.BarPercent);
        Assert.True(view.BarWarning);
        Assert.Equal($"{usedGb} GB of 65 GB used", view.Used);
        Assert.Equal("0 MB free", view.Free);
        Assert.Equal("Your storage is full. New photos can't be backed up.", view.Warning);
        Assert.Null(view.ServerNote); // one message is enough
    }

    [Theory]
    [InlineData("Disk")]
    [InlineData("ServerLimit")]
    public void ServerWithLessRoomThanTheLimit_ShowsTheRealRoom_AndSaysSo(string limitedBy)
    {
        var view = View(30 * Gb, 65 * Gb, room: 5 * Gb, limitedBy: limitedBy);

        Assert.Equal("30 GB of 65 GB used", view.Used);
        Assert.Equal("5 GB free", view.Free);
        Assert.Equal("The server has only 5 GB left for you.", view.ServerNote);
        Assert.Null(view.Warning);
    }

    [Fact]
    public void FullServer_WithRoomLeftInTheLimit_IsSaid()
    {
        var view = View(30 * Gb, 65 * Gb, room: 0, limitedBy: "Disk", accepted: false);

        Assert.Equal(46, view.BarPercent);
        Assert.Equal("0 MB free", view.Free);
        Assert.Equal("The server is full. New photos can't be backed up.", view.ServerNote);
    }

    [Fact]
    public void FullServer_WithoutALimit_IsStillSaid()
    {
        var view = View(30 * Gb, quota: null, room: 0, limitedBy: "Disk", accepted: false);

        Assert.Null(view.BarPercent);
        Assert.Equal("The server is full. New photos can't be backed up.", view.ServerNote);
    }

    [Fact]
    public void AlmostFull_AndAServerWithEvenLessRoom_SaysBoth()
    {
        var view = View(60 * Gb, 65 * Gb, room: 1 * Gb, limitedBy: "Disk");

        Assert.Equal("Your storage is almost full.", view.Warning);
        Assert.Equal("The server has only 1 GB left for you.", view.ServerNote);
    }

    [Theory]
    [InlineData(0, "0 MB used")]
    [InlineData(800 * Mb, "800 MB used")]
    [InlineData(12 * Gb + 300 * Mb, "12 GB used")]
    [InlineData(2 * Gb + 512 * Mb, "2.5 GB used")]
    [InlineData(1500 * Gb, "1,500 GB used")]
    public void Sizes_AreWrittenTheSameWayOnEveryPhone(long bytes, string expected) =>
        Assert.Equal(expected, View(bytes, quota: null, room: Gb).Used);
}
