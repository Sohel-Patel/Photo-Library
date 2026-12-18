using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

public class UploadLogReaderTests
{
    private const string Id = "2d353f28e63b4353acab46d3674b163b-c13f210759efab62883771d7f9c3e2e3";

    private static string Post(long length) => $"[12:30:48 INF] HTTP POST /api/v1/uploads responded 201 in 2.1 ms [Upload-Length {length}]";
    private static string Head(long offset, string id = Id) => $"[12:30:49 INF] HTTP HEAD /api/v1/uploads/{id} responded 200 in 1.5 ms [Upload-Offset {offset}]";
    private static string Patch(long offset, string id = Id) => $"[12:30:50 INF] HTTP PATCH /api/v1/uploads/{id} responded 204 in 90.0 ms [Upload-Offset {offset}]";

    [Fact]
    public void TheRealLogOfPartD_WentOnFromItsSavedPlace()
    {
        // The passing run of 2026-12-18: PATCH 0 and 8 MiB, the Wi-Fi goes off, HEAD says 16 MiB, PATCH goes on from 16 MiB.
        var log = new[]
        {
            Post(85_494_155), Head(0), Patch(0), Patch(8_388_608), Head(16_777_216),
            Patch(16_777_216), Patch(25_165_824), Patch(33_554_432), Patch(83_886_080),
        };

        var summary = UploadLogReader.ForFile(log, 85_494_155);

        Assert.Equal(1, summary.Starts);
        Assert.Equal([16_777_216L], summary.ResumeOffsets);
        Assert.Equal(0, summary.RepeatedPieces);
        Assert.Equal(83_886_080, summary.LastOffset);
        Assert.True(summary.WentOnFromItsSavedPlace);
    }

    [Fact]
    public void OtherUploadsOnTheSameLink_AreNotCounted()
    {
        // Five other files (other lengths) are sent before and after; only the one with our length is read.
        var other = "aaaa-bbbb";
        var log = new List<string> { Post(85_492_395), Head(0, other), Patch(0, other), Patch(8_388_608, other), Head(8_388_608, other), Patch(8_388_608, other) };
        log.AddRange([Post(85_494_155), Head(0), Patch(0), Patch(8_388_608), Head(16_777_216), Patch(16_777_216)]);
        log.AddRange([Post(85_485_502), Head(0, other), Patch(0, other)]);

        var summary = UploadLogReader.ForFile(log, 85_494_155);

        Assert.Equal(1, summary.Starts);
        Assert.Equal(0, summary.RepeatedPieces);
        Assert.True(summary.WentOnFromItsSavedPlace);
    }

    [Fact]
    public void AnUploadThatWasStartedOver_IsNotWentOn()
    {
        var log = new[] { Post(1000), Head(0), Patch(0), Post(1000), Head(0, "x-y"), Patch(0, "x-y") };

        var summary = UploadLogReader.ForFile(log, 1000);

        Assert.Equal(2, summary.Starts);
        Assert.False(summary.WentOnFromItsSavedPlace);
    }

    [Fact]
    public void APieceSentTwice_IsFound()
    {
        var log = new[] { Post(1000), Head(0), Patch(0), Patch(500), Head(800), Patch(500) };

        var summary = UploadLogReader.ForFile(log, 1000);

        Assert.True(summary.RepeatedPieces >= 1);
        Assert.False(summary.WentOnFromItsSavedPlace);
    }

    [Fact]
    public void ANewPatchThatDoesNotBeginWhereTheServerSaid_IsFound()
    {
        var log = new[] { Post(1000), Head(0), Patch(0), Head(400), Patch(0) };

        Assert.False(UploadLogReader.ForFile(log, 1000).WentOnFromItsSavedPlace);
    }

    [Fact]
    public void AnUploadThatWasNeverCut_HasNoResumeAndIsNotWentOn()
    {
        var log = new[] { Post(1000), Head(0), Patch(0), Patch(500) };

        var summary = UploadLogReader.ForFile(log, 1000);

        Assert.Empty(summary.ResumeOffsets);
        Assert.False(summary.WentOnFromItsSavedPlace);
    }

    [Fact]
    public void NoLinesForTheFile_GiveZeroStarts()
    {
        var summary = UploadLogReader.ForFile([Post(5), Head(0), Patch(0)], 1000);

        Assert.Equal(0, summary.Starts);
        Assert.False(summary.WentOnFromItsSavedPlace);
    }
}
