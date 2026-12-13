using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Task 3.8e: the scanner module is checked, and installed with a progress text, before the scanner opens.</summary>
public class ScannerPreparationTests
{
    private sealed class FakeModule : IScannerModule
    {
        public bool Available { get; set; }
        public bool InstallWorks { get; set; } = true;
        public bool AvailabilityThrows { get; set; }
        public bool InstallThrows { get; set; }
        public int[] Percents { get; set; } = [];
        public int InstallCalls { get; private set; }

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) =>
            AvailabilityThrows ? throw new InvalidOperationException("no answer") : Task.FromResult(Available);

        public Task<bool> InstallAsync(IProgress<int?> percent, CancellationToken cancellationToken)
        {
            InstallCalls++;
            if (InstallThrows)
            {
                throw new InvalidOperationException("no internet");
            }

            percent.Report(null);
            foreach (var p in Percents)
            {
                percent.Report(p);
            }

            return Task.FromResult(InstallWorks);
        }
    }

    private sealed class Texts : IProgress<string>
    {
        public List<string> All { get; } = [];
        public void Report(string value) => All.Add(value);
    }

    [Fact]
    public async Task ModuleAlreadyThere_ScannerStartsAtOnce_NothingIsInstalled()
    {
        var module = new FakeModule { Available = true };
        var texts = new Texts();

        var result = await new ScannerPreparation(module).PrepareAsync(texts, CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(0, module.InstallCalls);
        Assert.Empty(texts.All);
    }

    [Fact]
    public async Task ModuleMissing_IsInstalled_WithProgressTexts_ThenScannerStarts()
    {
        var module = new FakeModule { Available = false, Percents = [10, 55, 100] };
        var texts = new Texts();

        var result = await new ScannerPreparation(module).PrepareAsync(texts, CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(1, module.InstallCalls);
        Assert.Equal(
            ["Downloading the scanner…", "Downloading the scanner…", "Downloading the scanner… 10%", "Downloading the scanner… 55%", "Downloading the scanner… 100%"],
            texts.All);
    }

    [Fact]
    public async Task ModuleMissing_AndInstallFails_GivesTheCalmMessage_ThatPointsToTypingTheAddress()
    {
        var module = new FakeModule { Available = false, InstallWorks = false };

        var result = await new ScannerPreparation(module).PrepareAsync(null, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(ScanOutcome.NotAvailable, result.Outcome);
        Assert.Equal(ScannerPreparation.NotReady, result.Reason);
        Assert.Contains("type the address", result.Reason);
    }

    [Fact]
    public async Task InstallThatThrows_GivesTheSameCalmMessage_NoCrash()
    {
        var module = new FakeModule { Available = false, InstallThrows = true };

        var result = await new ScannerPreparation(module).PrepareAsync(null, CancellationToken.None);

        Assert.Equal(ScanOutcome.NotAvailable, result!.Outcome);
        Assert.DoesNotContain("no internet", result.Reason);
    }

    [Fact]
    public async Task CheckThatThrows_StillTriesTheInstall()
    {
        var module = new FakeModule { AvailabilityThrows = true };

        var result = await new ScannerPreparation(module).PrepareAsync(null, CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(1, module.InstallCalls);
    }

    [Theory]
    [InlineData(null, "Downloading the scanner…")]
    [InlineData(0, "Downloading the scanner… 0%")]
    [InlineData(42, "Downloading the scanner… 42%")]
    [InlineData(150, "Downloading the scanner…")]
    public void DownloadingText_ShowsThePercentOnlyWhenKnown(int? percent, string expected) =>
        Assert.Equal(expected, ScannerPreparation.DownloadingText(percent));
}
