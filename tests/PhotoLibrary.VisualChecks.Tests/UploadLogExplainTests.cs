using PhotoLibrary.VisualChecks;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Gate 4.3: the diagnostics of check 3.8 Part D (what happened to ONE file) and the way to run a check against another checkout.</summary>
public class UploadLogExplainTests
{
    private const string Ours = "aaaa0000-1111bbbb";
    private const string Other = "cccc0000-2222dddd";

    private static string Post(long length) => $"[16:26:36 INF] HTTP POST /api/v1/uploads responded 201 in 2.1 ms [Upload-Length {length}]";
    private static string Patch(string id, long offset, int status = 204) => $"[16:26:37 INF] HTTP PATCH /api/v1/uploads/{id} responded {status} in 90.0 ms [Upload-Offset {offset}]";

    [Fact]
    public void TheRealFailureOfGate43_ShowsTheLockedHeadTheDeleteAndTheSecondStart()
    {
        // 16:26 to 16:27 on the Oppo: the Wi-Fi came back, HEAD got 423 (no bracket at the end of the line), the app deleted the upload and began again.
        var log = new[]
        {
            Post(85_493_576),
            $"[16:26:36 INF] HTTP HEAD /api/v1/uploads/{Ours} responded 200 in 0.6 ms [Upload-Offset 0]",
            Patch(Ours, 0), Patch(Ours, 8_388_608),
            $"[16:27:10 INF] HTTP HEAD /api/v1/uploads/{Ours} responded 423 in 1.0 ms",
            $"[16:27:10 INF] HTTP DELETE /api/v1/uploads/{Ours} responded 423 in 1.0 ms",
            Post(85_493_576),
            $"[16:27:10 INF] HTTP HEAD /api/v1/uploads/{Other} responded 200 in 0.6 ms [Upload-Offset 0]",
        };

        var lines = UploadLogReader.ExplainFile(log, 85_493_576);

        Assert.Contains(lines, l => l.Contains("NEW UPLOAD CREATED") && l.Contains("start number 1"));
        Assert.Contains(lines, l => l.Contains("server answered HEAD") && l.Contains("answer 423"));
        Assert.Contains(lines, l => l.Contains("DELETED the upload"));
        Assert.Contains(lines, l => l.Contains("piece (PATCH) starting at 8,388,608") && l.Contains("answered 204"));
        Assert.Contains(lines, l => l.Contains("start number 2"));
        Assert.Equal(2, lines.Count(l => l.Contains("NEW UPLOAD CREATED")));
    }

    [Fact]
    public void OtherFilesLines_AreLeftOut()
    {
        var log = new[] { Post(5_000), Patch(Other, 0), Post(85_493_576), Patch(Ours, 0), Post(7_000), Patch("eeee0000-3333ffff", 0) };

        var lines = UploadLogReader.ExplainFile(log, 85_493_576);

        Assert.Equal(2, lines.Count); // our POST and our one PATCH
        Assert.DoesNotContain(lines, l => l.Contains("5,000") || l.Contains("7,000"));
    }

    [Fact]
    public void AnotherCheckout_IsUsedWhenNamed_AndMustHaveTheSolutionFile()
    {
        var folder = Path.Combine(Path.GetTempPath(), "pl-repo-root-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Assert.Throws<VisualCheckException>(() => TempServer.FindRepoRoot(AppContext.BaseDirectory, folder)); // no solution file in it

            File.WriteAllText(Path.Combine(folder, "PhotoLibrary.slnx"), "<Solution />");
            Assert.Equal(Path.GetFullPath(folder), TempServer.FindRepoRoot(AppContext.BaseDirectory, folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void WithoutAnotherCheckout_TheRepositoryAboveTheToolIsFound()
    {
        var root = TempServer.FindRepoRoot(AppContext.BaseDirectory, null);

        Assert.True(File.Exists(Path.Combine(root, "PhotoLibrary.slnx")));
    }
}
