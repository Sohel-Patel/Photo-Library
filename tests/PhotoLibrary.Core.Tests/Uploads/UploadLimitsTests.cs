using PhotoLibrary.Core.Uploads;

namespace PhotoLibrary.Core.Tests.Uploads;

public class UploadLimitsTests
{
    private const long Mb = 1024L * 1024;
    private const long Gb = 1024L * Mb;

    // A normal situation where everything fits: a 5 MB photo, lots of space everywhere.
    private static readonly UploadLimitInput Normal = new(
        FileSizeBytes: 5 * Mb,
        MaxFileSizeBytes: 4 * Gb,
        UserUsedBytes: 10 * Gb,
        UserQuotaBytes: 100 * Gb,
        ServerUsedBytes: 50 * Gb,
        ServerMaxBytes: 290 * Gb,
        FreeDiskBytes: 200 * Gb,
        MinFreeDiskBytes: 5 * Gb);

    [Fact]
    public void Upload_within_all_limits_is_allowed()
    {
        Assert.True(UploadLimits.IsAllowed(Normal, out var reason));
        Assert.Equal("", reason);
    }

    [Fact]
    public void No_user_quota_and_no_server_limit_means_no_limit()
    {
        var input = Normal with { UserQuotaBytes = null, ServerMaxBytes = null, UserUsedBytes = 5000 * Gb };

        Assert.True(UploadLimits.IsAllowed(input, out _));
    }

    [Fact]
    public void Empty_file_is_refused()
    {
        Assert.False(UploadLimits.IsAllowed(Normal with { FileSizeBytes = 0 }, out var reason));
        Assert.Contains("empty", reason);
    }

    [Fact]
    public void File_too_big_is_refused()
    {
        var input = Normal with { FileSizeBytes = 5 * Gb };

        Assert.False(UploadLimits.IsAllowed(input, out var reason));
        Assert.Contains("largest file", reason);
    }

    [Fact]
    public void User_quota_full_upload_is_refused()
    {
        var input = Normal with { UserUsedBytes = 100 * Gb - Mb }; // 1 MB left, photo is 5 MB

        Assert.False(UploadLimits.IsAllowed(input, out var reason));
        Assert.Contains("Your storage is full", reason);
    }

    [Fact]
    public void File_that_exactly_fills_the_quota_is_allowed()
    {
        var input = Normal with { UserUsedBytes = 100 * Gb - 5 * Mb };

        Assert.True(UploadLimits.IsAllowed(input, out _));
    }

    [Fact]
    public void Server_limit_reached_upload_is_refused()
    {
        var input = Normal with { ServerUsedBytes = 290 * Gb };

        Assert.False(UploadLimits.IsAllowed(input, out var reason));
        Assert.Contains("server is full", reason);
    }

    [Fact]
    public void Disk_almost_full_upload_is_refused()
    {
        var input = Normal with { FreeDiskBytes = 5 * Gb + Mb }; // after the 5 MB photo, less than 5 GB is free

        Assert.False(UploadLimits.IsAllowed(input, out var reason));
        Assert.Contains("almost full", reason);
    }

    // ----- Room: how much more can this user upload? -----

    [Fact]
    public void Room_IsTheSmallestOfDiskServerAndQuota_AndNamesIt()
    {
        // Room by disk: 200 - 5 = 195 GB. By server: 290 - 50 = 240 GB. By quota: 100 - 10 = 90 GB.
        Assert.Equal(new UploadRoom(90 * Gb, UploadLimitKind.YourQuota), UploadLimits.Room(Normal));

        var serverTight = Normal with { ServerMaxBytes = 80 * Gb };  // 30 GB left on the server
        Assert.Equal(new UploadRoom(30 * Gb, UploadLimitKind.ServerLimit), UploadLimits.Room(serverTight));

        var diskTight = Normal with { FreeDiskBytes = 20 * Gb };     // 15 GB until MinFree
        Assert.Equal(new UploadRoom(15 * Gb, UploadLimitKind.Disk), UploadLimits.Room(diskTight));
    }

    [Fact]
    public void Room_WithNoQuotaAndNoServerLimit_IsTheDiskRoom()
    {
        var input = Normal with { UserQuotaBytes = null, ServerMaxBytes = null };

        Assert.Equal(new UploadRoom(195 * Gb, UploadLimitKind.Disk), UploadLimits.Room(input));
    }

    [Fact]
    public void Room_WhenTwoLimitsAreEqual_NamesTheOneIsAllowedWouldReport()
    {
        var quotaAndServer = Normal with { UserQuotaBytes = 50 * Gb, UserUsedBytes = 0, ServerMaxBytes = 100 * Gb, ServerUsedBytes = 50 * Gb };
        Assert.Equal(UploadLimitKind.YourQuota, UploadLimits.Room(quotaAndServer).LimitedBy);

        var serverAndDisk = Normal with { UserQuotaBytes = null, ServerMaxBytes = 195 * Gb, ServerUsedBytes = 0 };
        Assert.Equal(UploadLimitKind.ServerLimit, UploadLimits.Room(serverAndDisk).LimitedBy);
    }

    [Fact]
    public void Room_NeverGoesBelowZero()
    {
        var overQuota = Normal with { UserUsedBytes = 120 * Gb };      // more than the quota (the quota was lowered)
        var diskBelowMinFree = Normal with { UserQuotaBytes = null, ServerMaxBytes = null, FreeDiskBytes = 3 * Gb };

        Assert.Equal(0, UploadLimits.Room(overQuota).Bytes);
        Assert.Equal(0, UploadLimits.Room(diskBelowMinFree).Bytes);
    }

    [Theory]
    [InlineData("disk")]
    [InlineData("server")]
    [InlineData("quota")]
    public void Room_AndIsAllowed_AgreeAtTheBorder(string tightLimit)
    {
        var input = tightLimit switch
        {
            "disk" => Normal with { FreeDiskBytes = 5 * Gb + 7 * Mb + 123 },
            "server" => Normal with { ServerMaxBytes = 50 * Gb + 7 * Mb + 123 },
            _ => Normal with { UserQuotaBytes = 10 * Gb + 7 * Mb + 123 },
        };
        var room = UploadLimits.Room(input).Bytes;

        Assert.Equal(7 * Mb + 123, room);
        Assert.True(UploadLimits.IsAllowed(input with { FileSizeBytes = room }, out _));          // exactly the room fits
        Assert.False(UploadLimits.IsAllowed(input with { FileSizeBytes = room + 1 }, out _));     // one byte more does not
    }
}
