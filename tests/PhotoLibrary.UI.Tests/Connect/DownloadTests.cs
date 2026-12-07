using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Download of an original in the phone app (task 3.3c): the file name, and the checks before the system gets the link.</summary>
public sealed class DownloadTests : IDisposable
{
    private const string Link = "/api/v1/files/0123456789abcdef0123456789abcdef/original?u=1&v=2&exp=3&sig=a%2Bb";
    private const string Info = "GET /api/v1/server/info";

    private readonly ConnectTestApp _app = new();
    private readonly RecordingStarter _starter = new();

    public void Dispose() => _app.Dispose();

    private sealed class RecordingStarter : IDownloadStarter
    {
        public List<(Uri Url, string FileName)> Started { get; } = [];

        public Exception? Fails { get; set; }

        public void Start(Uri url, string fileName)
        {
            if (Fails is not null)
            {
                throw Fails;
            }

            Started.Add((url, fileName));
        }
    }

    private FileDownloader Downloader() => new(_app.Connection, _app.Home, _app.Trust, _starter);

    // ----- The file name -----

    [Theory]
    [InlineData("IMG_20241228_144200.jpg", "IMG_20241228_144200.jpg")]
    [InlineData("Holiday photo (1).HEIC", "Holiday photo (1).HEIC")]
    [InlineData("Ünïcode ✓ 写真.jpg", "Ünïcode ✓ 写真.jpg")]
    public void DownloadFileName_KeepsAGoodName(string name, string expected)
    {
        Assert.Equal(expected, DownloadFileName.Clean(name));
    }

    [Theory]
    [InlineData("../../Android/data/evil.jpg", "evil.jpg")]
    [InlineData(@"..\..\evil.jpg", "evil.jpg")]
    [InlineData("/sdcard/Download/x.jpg", "x.jpg")]
    [InlineData("folder/sub/photo.jpg", "photo.jpg")]
    public void DownloadFileName_HasNoFolder(string name, string expected)
    {
        Assert.Equal(expected, DownloadFileName.Clean(name));
    }

    [Fact]
    public void DownloadFileName_HasNoControlCharacters()
    {
        Assert.Equal("ab.jpg", DownloadFileName.Clean("a\u0000b\r\n\t.jpg"));
        Assert.Equal("gpj.exe", DownloadFileName.Clean("\u202Egpj.exe"));
    }

    [Fact]
    public void DownloadFileName_ReplacesLettersThatAndroidRefuses()
    {
        Assert.Equal("a_b_c_d_e_f_g.jpg", DownloadFileName.Clean("a:b*c?d\"e<f>g.jpg"));
        Assert.Equal("a_b.jpg", DownloadFileName.Clean("a|b.jpg"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("../")]
    [InlineData("\u0000\u0001")]
    [InlineData(" . . ")]
    public void EmptyDownloadFileName_BecomesPhoto(string? name)
    {
        Assert.Equal("photo", DownloadFileName.Clean(name));
    }

    [Fact]
    public void DownloadFileName_HasNoHiddenFileDotOrSpaceAtTheEnds()
    {
        Assert.Equal("secret.jpg", DownloadFileName.Clean("..secret.jpg"));
        Assert.Equal("a.jpg", DownloadFileName.Clean("  a.jpg  "));
        Assert.Equal("a", DownloadFileName.Clean("a. ."));
    }

    [Fact]
    public void LongDownloadFileName_IsShortened_AndKeepsItsExtension()
    {
        var cleaned = DownloadFileName.Clean(new string('x', 500) + ".jpeg");

        Assert.Equal(DownloadFileName.MaxLength, cleaned.Length);
        Assert.EndsWith(".jpeg", cleaned);
    }

    [Fact]
    public void LongDownloadFileName_IsNotCutInsideAnEmoji()
    {
        var cleaned = DownloadFileName.Clean(new string('x', DownloadFileName.MaxLength - 6) + "😀😀😀😀" + ".jpg");

        Assert.EndsWith(".jpg", cleaned);
        Assert.True(cleaned.Length <= DownloadFileName.MaxLength);
        for (var i = 0; i < cleaned.Length; i++)
        {
            Assert.Equal(char.IsHighSurrogate(cleaned[i]), i + 1 < cleaned.Length && char.IsLowSurrogate(cleaned[i + 1]));
        }
    }

    // ----- The checks before the system gets the link -----

    [Fact]
    public async Task Download_AsksTheServerWhoItIsFirst()
    {
        await _app.SaveServerAsync();
        _app.Server.Log.Clear();

        var outcome = await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.True(outcome.Started);
        Assert.Equal([Info], _app.Server.Log); // one question to server/info, no token
        var started = Assert.Single(_starter.Started);
        Assert.Equal("http://192.168.1.20:5080" + Link, started.Url.AbsoluteUri); // the signature part is exactly as the server made it
        Assert.Equal("IMG_1.jpg", started.FileName);
    }

    [Fact]
    public async Task Download_FromADifferentServer_StartsNothing()
    {
        await _app.SaveServerAsync(id: ConnectTestApp.OtherServerId); // the app is logged in to another server than the one that answers
        var message = "";
        _app.Trust.DifferentServerFound += text => message = text;

        var outcome = await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.False(outcome.Started);
        Assert.Empty(_starter.Started);
        Assert.Contains("is not the one you logged in to", outcome.Message);
        Assert.NotEqual("", message); // the app also tells the person (it goes to the Connect page)
        Assert.Equal([Info], _app.Server.Log); // nothing but the question went to it
    }

    [Fact]
    public async Task Download_WhenNobodyAnswers_StartsNothing()
    {
        await _app.SaveServerAsync();
        _app.Server.IsDown = true;

        var outcome = await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.False(outcome.Started);
        Assert.Empty(_starter.Started);
        Assert.Contains("192.168.1.20", outcome.Message);
    }

    [Fact]
    public async Task EveryDownload_AsksTheServerAgain_EvenWhenTheLastAnswerIsNew()
    {
        // The download goes around the app's request chain, so it cannot lean on the "yes" that the chain keeps.
        await _app.SaveServerAsync();
        var downloader = Downloader();
        await _app.Trust.VerifyAsync(CancellationToken.None); // the app already knows this server is the right one
        _app.Server.Log.Clear();

        await downloader.DownloadAsync(Link, "a.jpg", CancellationToken.None);
        await downloader.DownloadAsync(Link, "b.jpg", CancellationToken.None);

        Assert.Equal([Info, Info], _app.Server.Log);
        Assert.Equal(2, _starter.Started.Count);
    }

    [Fact]
    public async Task ServerSwappedAfterTheLastCheck_GetsNoDownload()
    {
        // A café network hands out the old address to another server while the app still holds an old "yes".
        await _app.SaveServerAsync();
        await _app.Trust.VerifyAsync(CancellationToken.None);
        _app.Server.ServerId = ConnectTestApp.OtherServerId;

        var outcome = await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.False(outcome.Started);
        Assert.Empty(_starter.Started);
    }

    [Fact]
    public async Task Download_ToAnInternetAddressWithPlainHttp_StartsNothing()
    {
        await _app.SaveServerAsync("http://203.0.113.9:5080/");
        _app.Server.Log.Clear();

        var outcome = await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.False(outcome.Started);
        Assert.Empty(_starter.Started);
        Assert.Empty(_app.Server.Log); // not even asked
    }

    [Fact]
    public async Task Download_ToAnInternetAddressWithHttps_IsAllowed()
    {
        await _app.SaveServerAsync("https://photos.example.org/");

        var outcome = await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.True(outcome.Started);
        Assert.Equal("https://photos.example.org" + Link, _starter.Started.Single().Url.AbsoluteUri);
    }

    [Theory]
    [InlineData("/api/v1/auth/me")]
    [InlineData("/api/v1/timeline/buckets")]
    [InlineData("/api/v1/files/0123456789abcdef0123456789abcdef/original/../../auth/me")]
    [InlineData("/api/v1/files/not-an-id/original?sig=1")]
    [InlineData("//evil.example/api/v1/files/0123456789abcdef0123456789abcdef/original")]
    [InlineData("https://evil.example/api/v1/files/0123456789abcdef0123456789abcdef/original")]
    [InlineData("api/v1/files/0123456789abcdef0123456789abcdef/original")]
    [InlineData("")]
    public async Task Download_OfALinkThatIsNotAFileOfTheServer_StartsNothing(string link)
    {
        await _app.SaveServerAsync();
        _app.Server.Log.Clear();

        var outcome = await Downloader().DownloadAsync(link, "IMG_1.jpg", CancellationToken.None);

        Assert.False(outcome.Started);
        Assert.Empty(_starter.Started);
        Assert.Empty(_app.Server.Log);
    }

    [Fact]
    public async Task Download_WithNoServerChosen_StartsNothing()
    {
        var outcome = await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.False(outcome.Started);
        Assert.Empty(_starter.Started);
    }

    [Fact]
    public async Task Download_SavesUnderTheCleanedName()
    {
        await _app.SaveServerAsync();

        var outcome = await Downloader().DownloadAsync(Link, "../../Android/data/x:y.jpg", CancellationToken.None);

        Assert.Equal("x_y.jpg", outcome.FileName);
        Assert.Equal("x_y.jpg", _starter.Started.Single().FileName);
    }

    [Fact]
    public async Task Download_WhenTheSystemRefuses_SaysSoInsteadOfCrashing()
    {
        await _app.SaveServerAsync();
        _starter.Fails = new InvalidOperationException("no download manager");

        var outcome = await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.False(outcome.Started);
        Assert.Equal("The download could not be started.", outcome.Message);
    }
}
