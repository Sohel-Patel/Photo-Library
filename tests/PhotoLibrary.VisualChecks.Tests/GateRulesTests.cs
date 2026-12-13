using System.Buffers.Binary;
using PhotoLibrary.VisualChecks;
using PhotoLibrary.VisualChecks.Checks;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Task 3.9a: the pure parts of the Phase 3 gate helpers 3.9-seed, 3.9-unseed and 3.9-proof (no phone needed).</summary>
public sealed class GateRulesTests
{
    private const long Gb = 1024L * 1024 * 1024;

    // ----- 3.9-seed: how many big videos fit -----

    [Fact]
    public void Seed_WithPlentyOfRoom_TakesAllEightVideos()
    {
        // The Oppo on 2026-12-13: 85 GB free, 4.4 GB of photos, the 4.1 GB too-big video, 8 videos of 3 GB.
        var plan = GateRules.ChoosePlan(85 * Gb, (long)(4.4 * Gb), (long)(4.1 * Gb), 3 * Gb, 8, 10 * Gb);

        Assert.NotNull(plan);
        Assert.Equal(8, plan.BigVideos);
        Assert.True(plan.FreeAfterBytes >= 10 * Gb);
    }

    [Fact]
    public void Seed_WithLessRoom_TakesFewerVideos_AndKeepsTenGbFree()
    {
        var plan = GateRules.ChoosePlan(30 * Gb, 4 * Gb, 4 * Gb, 3 * Gb, 8, 10 * Gb);

        Assert.NotNull(plan);
        Assert.Equal(4, plan.BigVideos); // 30 - 4 - 4 = 22 GB left over; 4 videos of 3 GB leave 10 GB, a fifth would leave 7
        Assert.True(plan.FreeAfterBytes >= 10 * Gb);
    }

    [Fact]
    public void Seed_PlanNeverLeavesLessThanTheWantedFreeSpace()
    {
        for (long free = 20; free <= 90; free++)
        {
            var plan = GateRules.ChoosePlan(free * Gb, 4 * Gb, 4 * Gb, 3 * Gb, 8, 10 * Gb);
            if (plan is not null)
            {
                Assert.True(plan.FreeAfterBytes >= 10 * Gb, $"free {free} GB");
                Assert.True(plan.BigVideos is >= 1 and <= 8);
            }
        }
    }

    [Fact]
    public void Seed_WithRoomForNoVideo_StopsWithNoPlan()
    {
        var plan = GateRules.ChoosePlan(20 * Gb, 4 * Gb, 4 * Gb, 3 * Gb, 8, 10 * Gb); // 20 - 8 = 12; one video leaves 9

        Assert.Null(plan);
    }

    [Fact]
    public void Seed_ZeroVideosAllowed_GivesNoPlan()
    {
        Assert.Null(GateRules.ChoosePlan(100 * Gb, Gb, Gb, Gb, 0, Gb));
    }

    // ----- 3.9-seed: the made-up video -----

    [Fact]
    public void MadeUpVideo_StartsWithTheRealClip_ThenAFreeBoxOfTheWholeRest()
    {
        var clip = new byte[] { 0, 0, 0, 8, (byte)'f', (byte)'t', (byte)'y', (byte)'p', 1, 2, 3 };
        long total = 4_297_064_448; // more than 4 GiB: needs the 64-bit size

        var start = GateRules.VideoStart(clip, total, 42);

        Assert.Equal(clip, start[..clip.Length]);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(start.AsSpan(clip.Length)));
        Assert.Equal("free", System.Text.Encoding.ASCII.GetString(start, clip.Length + 4, 4));
        Assert.Equal((ulong)(total - clip.Length), BinaryPrimitives.ReadUInt64BigEndian(start.AsSpan(clip.Length + 8)));
    }

    [Fact]
    public void TwoMadeUpVideos_DifferInTheirFirstBytes_SoTheyAreDifferentFiles()
    {
        var clip = new byte[100];

        Assert.NotEqual(GateRules.VideoStart(clip, 1_000_000, 1), GateRules.VideoStart(clip, 1_000_000, 2));
    }

    [Fact]
    public void MadeUpVideo_SmallerThanTheClip_IsRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => GateRules.VideoStart(new byte[100], 100, 1));
    }

    [Fact]
    public void GateFolders_AreOnlyTheTwoGateFolders_NeverTheCameraFolder()
    {
        Assert.Equal("/sdcard/DCIM/PL-gate", GateRules.PhotosFolder);
        Assert.Equal("/sdcard/DCIM/PL-gate-big", GateRules.BigFolder);
        Assert.StartsWith("/sdcard/DCIM/PL-gate", GateRules.PhotosFolder);
        Assert.DoesNotContain("Camera", GateRules.PhotosFolder + GateRules.BigFolder);
    }

    // ----- 3.9-proof: reading the phone -----

    [Fact]
    public void FreeSpace_IsReadFromDfInKilobytes()
    {
        const string df = "Filesystem     1K-blocks      Used Available Use% Mounted on\n/dev/fuse      230000000 140000000  88000000  62% /storage/emulated\n";

        Assert.Equal(88_000_000L * 1024, GateRules.FreeBytes(df));
    }

    [Fact]
    public void MediaRows_CountItemsAndBytes_AndLeaveOutPendingItems()
    {
        const string answer = "Row: 0 _size=1000, is_pending=0\nRow: 1 _size=2500, is_pending=0\nRow: 2 _size=999999, is_pending=1\n";

        var (count, bytes) = GateRules.MediaRows(answer);

        Assert.Equal(2, count);
        Assert.Equal(3500, bytes);
    }

    [Fact]
    public void MediaRows_WithNoRows_AreZero()
    {
        Assert.Equal((0, 0L), GateRules.MediaRows("No result found.\n"));
    }

    [Fact]
    public void Sha256Lines_GiveTheHashAndTheFileName()
    {
        var hash = new string('A', 64);

        var lines = GateRules.Sha256Lines($"{hash}  /sdcard/DCIM/Camera/IMG_0001.jpg\nnot a line\n");

        Assert.Single(lines);
        Assert.Equal(new string('a', 64), lines[0].Hash);
        Assert.Equal("IMG_0001.jpg", lines[0].FileName);
    }

    [Fact]
    public void BackupTabCounts_AreReadFromTheWordsOnTheScreen()
    {
        var nodes = new[] { "Backup", "Backed up", "1,234", "Waiting", "0", "Too big", "1 ›", "Deleted on the server", "2 ›", "Something else", "5" }
            .Select(text => new ScreenNode(text, "android.widget.TextView", false, true, false, 0, 0, 10, 10))
            .ToList();

        var counts = GateRules.BackupTabCounts(nodes);

        Assert.Equal(1234, counts["Backed up"]);
        Assert.Equal(0, counts["Waiting"]);
        Assert.Equal(1, counts["Too big"]);
        Assert.Equal(2, counts["Deleted on the server"]);
        Assert.False(counts.ContainsKey("Something else"));
    }

    [Fact]
    public void BackupTabCounts_ALabelWithoutANumber_IsLeftOut()
    {
        var nodes = new[] { "Backed up", "Waiting", "7" }
            .Select(text => new ScreenNode(text, "android.widget.TextView", false, true, false, 0, 0, 10, 10))
            .ToList();

        var counts = GateRules.BackupTabCounts(nodes);

        Assert.False(counts.ContainsKey("Backed up"));
        Assert.Equal(7, counts["Waiting"]);
    }

    // ----- 3.9-proof: the server's log -----

    [Fact]
    public void UploadLog_AStopAndAGoOn_IsSeenAsAResume_NotAsANewStart()
    {
        string[] log =
        [
            "2026-12-14 10:00:00.000 +05:30 [INF] HTTP POST /api/v1/uploads responded 201 in 5.0000 ms [Upload-Length 3221225472]",
            "2026-12-14 10:00:01.000 +05:30 [INF] HTTP PATCH /api/v1/uploads/aaa responded 204 in 900.0000 ms [Upload-Offset 0]",
            "2026-12-14 10:00:02.000 +05:30 [INF] HTTP PATCH /api/v1/uploads/aaa responded 204 in 900.0000 ms [Upload-Offset 5242880]",
            "2026-12-14 10:05:00.000 +05:30 [INF] HTTP HEAD /api/v1/uploads/aaa responded 200 in 1.0000 ms [Upload-Offset 10485760]",
            "2026-12-14 10:05:01.000 +05:30 [INF] HTTP PATCH /api/v1/uploads/aaa responded 204 in 900.0000 ms [Upload-Offset 10485760]",
            "2026-12-14 10:05:02.000 +05:30 [INF] Saved big.mp4 as library/x/big.mp4 (3221225472 bytes, taken 2026-12-14 10:00, date from FileTime)",
        ];

        var summary = GateRules.UploadLog(log);

        Assert.Equal(1, summary.Starts);
        Assert.Equal(1, summary.Heads);
        Assert.Equal(3, summary.Patches);
        Assert.Equal(1, summary.Saved);
        var resumed = Assert.Single(summary.Resumed);
        Assert.Equal("aaa", resumed.UploadId);
        Assert.Equal(10485760, resumed.Offset);
    }

    [Fact]
    public void UploadLog_APatchWithAnOffsetButNoHead_IsNotAResume()
    {
        string[] log =
        [
            "2026-12-14 10:00:00.000 +05:30 [INF] HTTP POST /api/v1/uploads responded 201 in 5.0000 ms [Upload-Length 100]",
            "2026-12-14 10:00:02.000 +05:30 [INF] HTTP PATCH /api/v1/uploads/bbb responded 204 in 9.0000 ms [Upload-Offset 5242880]",
        ];

        Assert.Empty(GateRules.UploadLog(log).Resumed);
    }

    [Fact]
    public void UploadLog_AUploadThatStartedAgain_ShowsAsAnExtraStart()
    {
        string[] log =
        [
            "[INF] HTTP POST /api/v1/uploads responded 201 in 5.0000 ms [Upload-Length 100]",
            "[INF] HTTP POST /api/v1/uploads responded 201 in 5.0000 ms [Upload-Length 100]",
            "2026-12-14 10:05:02.000 +05:30 [INF] Saved a.jpg as library/x/a.jpg (100 bytes, taken 2026-12-14 10:00, date from Exif)",
        ];

        var summary = GateRules.UploadLog(log);

        Assert.Equal(2, summary.Starts);
        Assert.Equal(1, summary.Saved);
    }

    [Fact]
    public void UploadLog_RefusedStartsAndOtherRequests_AreNotCounted()
    {
        string[] log =
        [
            "[INF] HTTP POST /api/v1/uploads responded 413 in 5.0000 ms [Upload-Length 9999999999]",
            "[INF] HTTP POST /api/v1/assets/check responded 200 in 5.0000 ms",
            "2026-12-14 10:00:00.000 +05:30 [INF] Upload abc not saved: the user already has this file",
        ];

        var summary = GateRules.UploadLog(log);

        Assert.Equal(0, summary.Starts);
        Assert.Equal(1, summary.NotSaved);
    }

    [Fact]
    public void UploadLog_TheRoutineHeadAfterTheFirstChunk_IsNotAResume()
    {
        string[] log =
        [
            "2026-12-14 10:00:00.000 +05:30 [INF] HTTP POST /api/v1/uploads responded 201 in 5.0000 ms [Upload-Length 3221225472]",
            "2026-12-14 10:00:00.300 +05:30 [INF] HTTP HEAD /api/v1/uploads/aaa responded 200 in 1.0000 ms [Upload-Offset 0]",
            "2026-12-14 10:00:01.000 +05:30 [INF] HTTP PATCH /api/v1/uploads/aaa responded 204 in 900.0000 ms [Upload-Offset 0]",
            "2026-12-14 10:00:02.000 +05:30 [INF] HTTP PATCH /api/v1/uploads/aaa responded 204 in 900.0000 ms [Upload-Offset 8388608]",
            "2026-12-14 10:00:02.500 +05:30 [INF] HTTP HEAD /api/v1/uploads/aaa responded 200 in 1.0000 ms [Upload-Offset 16777216]",
        ];

        var summary = GateRules.UploadLog(log);

        Assert.Equal(2, summary.Heads);
        Assert.Empty(summary.Resumed);
    }

    [Fact]
    public void UploadLog_ARealResume_ReportsWhereTheServerSaidItStood_AndTheQuietTime()
    {
        string[] log =
        [
            "2026-12-14 10:00:00.000 +05:30 [INF] HTTP POST /api/v1/uploads responded 201 in 5.0000 ms [Upload-Length 3221225472]",
            "2026-12-14 10:00:01.000 +05:30 [INF] HTTP PATCH /api/v1/uploads/aaa responded 204 in 900.0000 ms [Upload-Offset 2877292544]",
            "2026-12-14 10:03:01.000 +05:30 [INF] HTTP HEAD /api/v1/uploads/aaa responded 200 in 1.0000 ms [Upload-Offset 2885681152]",
            "2026-12-14 10:03:02.000 +05:30 [INF] HTTP PATCH /api/v1/uploads/aaa responded 204 in 900.0000 ms [Upload-Offset 2885681152]",
            "2026-12-14 10:03:03.000 +05:30 [INF] HTTP HEAD /api/v1/uploads/aaa responded 200 in 1.0000 ms [Upload-Offset 2894069760]",
        ];

        var resumed = Assert.Single(GateRules.UploadLog(log).Resumed);

        Assert.Equal("aaa", resumed.UploadId);
        Assert.Equal(2885681152, resumed.Offset);
        Assert.Equal(180, resumed.QuietSeconds);
    }

    [Fact]
    public void UploadLog_TwoStopsOfTheSameUpload_AreTwoResumes()
    {
        string[] log =
        [
            "2026-12-14 10:00:01.000 +05:30 [INF] HTTP PATCH /api/v1/uploads/aaa responded 204 in 900.0000 ms [Upload-Offset 100]",
            "2026-12-14 10:01:00.000 +05:30 [INF] HTTP HEAD /api/v1/uploads/aaa responded 200 in 1.0000 ms [Upload-Offset 200]",
            "2026-12-14 10:01:01.000 +05:30 [INF] HTTP PATCH /api/v1/uploads/aaa responded 204 in 900.0000 ms [Upload-Offset 200]",
            "2026-12-14 10:05:00.000 +05:30 [INF] HTTP HEAD /api/v1/uploads/aaa responded 200 in 1.0000 ms [Upload-Offset 300]",
        ];

        Assert.Equal([200L, 300L], GateRules.UploadLog(log).Resumed.Select(r => r.Offset).ToArray());
    }

    // ----- 3.9-seed: waiting for Android's media scan -----

    [Fact]
    public void GateFolderRows_CountOnlyTheGateFolders_AndKeepPendingItemsApart()
    {
        const string answer =
            "Row: 0 _size=100, is_pending=0, relative_path=DCIM/PL-gate/\n" +
            "Row: 1 _size=200, is_pending=0, relative_path=DCIM/PL-gate-big/\n" +
            "Row: 2 _size=NULL, is_pending=1, relative_path=DCIM/PL-gate/\n" +
            "Row: 3 _size=300, is_pending=0, relative_path=DCIM/Camera/\n" +
            "Row: 4 _size=400, is_pending=0, relative_path=Download/\n";

        var count = GateRules.GateFolderRows(answer);

        Assert.Equal(2, count.Listed);
        Assert.Equal(1, count.Pending);
        Assert.Equal(3, count.Total);
    }

    [Fact]
    public void MediaScan_IsNotFinished_WhileTheCountStillGrows()
    {
        var readings = new[] { new GateRules.GateMediaCount(300, 0), new GateRules.GateMediaCount(500, 0), new GateRules.GateMediaCount(626, 0) };

        Assert.False(GateRules.MediaScanFinished(readings, expectedFiles: 663)); // too few files listed yet
        Assert.False(GateRules.MediaScanFinished([new(663, 0), new(663, 0)], expectedFiles: 663)); // not three readings yet
        Assert.False(GateRules.MediaScanFinished([new(600, 0), new(663, 0), new(663, 0)], expectedFiles: 663)); // still changing
    }

    [Fact]
    public void MediaScan_IsFinished_WhenEveryFileIsInTheListAndTheNumbersStayTheSame()
    {
        Assert.True(GateRules.MediaScanFinished([new(500, 0), new(662, 1), new(662, 1), new(662, 1)], expectedFiles: 663)); // one copy stays "being written" for good
    }

    // ----- the check list -----

    [Fact]
    public void TheThreeGateHelpers_AreInTheCheckList_AndOnlyTheProofNeedsTheLogin()
    {
        Assert.False(CheckList.All.Single(check => check.Name == "3.9-seed").NeedsLogin);
        Assert.False(CheckList.All.Single(check => check.Name == "3.9-unseed").NeedsLogin);
        Assert.True(CheckList.All.Single(check => check.Name == "3.9-proof").NeedsLogin);
    }

    [Fact]
    public void TheSeedHelper_ChangesNothingOutsideItsTwoFoldersOnThePhone()
    {
        var code = File.ReadAllText(Path.Combine(FindRepoRoot(), "tools", "PhotoLibrary.VisualChecks", "Checks", "PhoneGateChecks.cs"));

        // Every "rm" in the helper names a folder constant, never a path made from text.
        Assert.Contains("rm -rf {folder}", code);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(code, "rm -"));
    }

    private static string FindRepoRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "CLAUDE.md")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The repository folder was not found.");
    }
}
