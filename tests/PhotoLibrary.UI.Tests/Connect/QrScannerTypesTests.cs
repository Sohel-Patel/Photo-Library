using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>The answer types of the QR scanner (task 3.5d).</summary>
public class QrScannerTypesTests
{
    [Fact]
    public void ScannedResult_HoldsTheText()
    {
        var result = ScanResult.Scanned("http://x/pair#v=1");

        Assert.Equal(ScanOutcome.Scanned, result.Outcome);
        Assert.Equal("http://x/pair#v=1", result.Text);
    }

    [Fact]
    public void CancelledResult_HasNoTextAndNoReason()
    {
        var result = ScanResult.Cancelled();

        Assert.Equal(ScanOutcome.Cancelled, result.Outcome);
        Assert.Null(result.Text);
        Assert.Null(result.Reason);
    }

    [Fact]
    public void NotAvailableResult_HoldsTheReason()
    {
        var result = ScanResult.NotAvailable("No Google Play services.");

        Assert.Equal(ScanOutcome.NotAvailable, result.Outcome);
        Assert.Equal("No Google Play services.", result.Reason);
    }

    [Fact]
    public void PrintingAScanResult_NeverShowsTheCode()
    {
        var result = ScanResult.Scanned("http://x/pair#v=1&code=SECRETSECRETSECRETSECRE");

        Assert.DoesNotContain("SECRET", result.ToString());
    }
}
