using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhotoLibrary.Server.Tests.WindowsService;

/// <summary>
/// The files that build our own small FFmpeg (task 4.8a), read as text: <c>deploy/ffmpeg</c> and <c>deploy/windows/build-ffmpeg.ps1</c>.
/// The build itself takes minutes, so it is not run here.
/// </summary>
public sealed partial class FfmpegBuildTests
{
    private static string BuildScript() => RepoFiles.Read("deploy", "ffmpeg", "build.sh");

    private static string WindowsScript() => RepoFiles.Read("deploy", "windows", "build-ffmpeg.ps1");

    private static string Notice() => RepoFiles.Read("deploy", "ffmpeg", "NOTICE.txt");

    private static JsonElement Pins() => JsonDocument.Parse(RepoFiles.Read("deploy", "ffmpeg", "ffmpeg.json")).RootElement;

    /// <summary>The lines that do something: without the comments, which may name a forbidden switch.</summary>
    private static string WithoutComments(string script) =>
        string.Join('\n', script.Split('\n').Where(line => !line.TrimStart().StartsWith('#')));

    [Fact]
    public void EveryPinnedFile_HasAChecksum_AndTheProgramToo()
    {
        var pins = Pins();
        var files = pins.GetProperty("source").EnumerateArray()
            .Concat(pins.GetProperty("toolPackages").EnumerateArray())
            .Append(pins.GetProperty("toolBase"))
            .ToList();

        Assert.True(files.Count > 20, $"only {files.Count} files are pinned");
        Assert.All(files, file => Assert.Matches(Sha256(), file.GetProperty("sha256").GetString()));
        Assert.Matches(Sha256(), pins.GetProperty("programSha256").GetString());
    }

    [Fact]
    public void EveryDownloadAddress_IsHttps()
    {
        var pins = Pins();
        var addresses = pins.GetProperty("source").EnumerateArray().Select(file => file.GetProperty("url").GetString())
            .Concat(pins.GetProperty("toolServers").EnumerateArray().Select(server => server.GetString()));

        Assert.All(addresses, address => Assert.StartsWith("https://", address));
    }

    [Fact]
    public void TheBuild_NeverUsesGplOrNonfreeParts_OrOtherLibraries()
    {
        var commands = WithoutComments(BuildScript());

        foreach (var forbidden in new[] { "--enable-gpl", "--enable-version3", "--enable-nonfree", "--enable-lib", "--enable-zlib" })
        {
            Assert.DoesNotContain(forbidden, commands);
        }

        Assert.Contains("--disable-everything", commands);
        Assert.Contains("--disable-autodetect", commands);
        Assert.Contains("--disable-network", commands);
    }

    [Theory]
    [InlineData("h264")]
    [InlineData("hevc")]
    [InlineData("vp9")]
    [InlineData("prores")]
    [InlineData("mpeg4")]
    [InlineData("h263")]
    public void TheBuild_CanReadThisVideoFormat(string format)
    {
        var decoders = Regex.Match(BuildScript(), "--enable-decoder=(\\S+)").Groups[1].Value.Split(',');
        Assert.Contains(format, decoders);
    }

    [Fact]
    public void TheBuild_UsesAFixedDate_SoItIsAlwaysTheSameProgram()
    {
        Assert.Matches(@"export SOURCE_DATE_EPOCH=\d+\s", BuildScript());
        Assert.Contains("--no-insert-timestamp", BuildScript());
    }

    [Fact]
    public void TheBuildScript_HasUnixLineEndings_BecauseBashNeedsThem()
    {
        Assert.DoesNotContain('\r', BuildScript());
        Assert.Contains("*.sh text eol=lf", RepoFiles.Read(".gitattributes"));
    }

    [Fact]
    public void TheWindowsScript_ChecksChecksumSignatureLicenceAndTheFinishedProgram()
    {
        var script = WindowsScript();
        Assert.Contains("gave a wrong file (SHA-256", script);
        Assert.Contains("VALIDSIG", script);
        Assert.Contains("$pins.signingKey", script);
        Assert.Contains("'--enable-gpl', '--enable-version3', '--enable-nonfree'", script);
        Assert.Contains("which is not part of Windows", script);
        Assert.Contains("The program is not the pinned one", script);
    }

    [Fact]
    public void TheWindowsScript_KeepsEverythingInTheLocalFolder_AndNeverAsksForAdministratorRights()
    {
        var script = WindowsScript();
        Assert.Contains(@"Join-Path $repo '.local\ffmpeg'", script);
        Assert.DoesNotContain("RunAs", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("winget", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(".local/", RepoFiles.Read(".gitignore").Replace("/.local", ".local", StringComparison.Ordinal));
    }

    [Fact]
    public void TheNotice_NamesTheSameVersionAndLicenceAsTheBuild()
    {
        var pins = Pins();
        var version = pins.GetProperty("version").GetString();
        var notice = Notice();

        Assert.Contains($"PhotoLibrary uses FFmpeg {version} ", notice);
        Assert.Contains($"ffmpeg-{version}.tar.xz", notice);
        Assert.Contains("version 2.1 or later", notice);
        Assert.Equal("LGPL version 2.1 or later", pins.GetProperty("license").GetString());
        Assert.Contains("Independent JPEG Group", notice);
        Assert.Contains("\"FfmpegPath\"", notice);
    }

    [Fact]
    public void TheBuild_CollectsTheLicenceOfEveryPartInsideTheProgram()
    {
        foreach (var licence in new[] { "COPYING.LGPLv2.1", "mingw-w64-runtime.txt", "mingw-w64-winpthreads.txt", "gcc-runtime-exception.txt", "gcc-GPLv3.txt" })
        {
            Assert.Contains(licence, WithoutComments(BuildScript()));
        }
    }

    [Fact]
    public void TheDeployFolder_HoldsOnlyText_NoProgramAndNoSourceArchive()
    {
        var folder = Path.Combine(RepoFiles.Root(), "deploy", "ffmpeg");
        var names = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(Path.GetFileName).Order(StringComparer.Ordinal);
        Assert.Equal(["NOTICE.txt", "build.sh", "ffmpeg.json"], names);
    }

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256();
}
