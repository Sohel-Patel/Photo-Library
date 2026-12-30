using System.Net;
using System.Security.Cryptography;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Download of an original in the phone app (task 3.3c): the file name, the checks before anything is loaded, and the file in Downloads (task 5.4f).</summary>
public sealed class DownloadTests : IDisposable
{
    private const string Link = "/api/v1/files/0123456789abcdef0123456789abcdef/original?u=1&v=2&exp=3&sig=a%2Bb";
    private const string Info = "GET /api/v1/server/info";
    private const string File = "GET /api/v1/files/0123456789abcdef0123456789abcdef/original";

    private static readonly byte[] Photo = [.. Enumerable.Range(0, 200_000).Select(i => (byte)(i * 7))];

    private readonly ConnectTestApp _app = new();
    private readonly PretendDownloads _downloads = new();

    public DownloadTests() => _app.Server.FileAnswer = () => Answer(new ByteArrayContent(Photo));

    public void Dispose() => _app.Dispose();

    private FileDownloader Downloader() =>
        new(_app.Connection, _app.Home, _app.Trust, _app.NewClient(), _downloads, _app.Clock);

    private static HttpResponseMessage Answer(HttpContent content, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = content };

    private void AssertNothingIsLeft()
    {
        Assert.Empty(_downloads.Saved);
        Assert.Equal(0, _downloads.HalfFiles);
    }

    /// <summary>The phone's Downloads folder in memory. Like Android it gives a taken name a number, and a file that is not finished is removed.</summary>
    private sealed class PretendDownloads : IDownloadsFolder
    {
        public List<(string Name, byte[] Bytes)> Saved { get; } = [];

        public int HalfFiles { get; private set; }

        public int Created { get; private set; }

        public Exception? CreateFails { get; set; }

        public bool FinishFails { get; set; }

        public long? FreeBytes { get; set; } = 1_000_000_000;

        /// <summary>The phone is full after this many bytes.</summary>
        public long FullAfter { get; set; } = long.MaxValue;

        /// <summary>Counts only, so a big video needs no memory in the test either.</summary>
        public Action<int>? CountOnly { get; set; }

        public Task<IDownloadFile> CreateAsync(string fileName, CancellationToken cancellationToken)
        {
            if (CreateFails is not null)
            {
                throw CreateFails;
            }

            Created++;
            HalfFiles++;
            return Task.FromResult<IDownloadFile>(new HalfFile(this, fileName));
        }

        private sealed class HalfFile(PretendDownloads folder, string name) : IDownloadFile
        {
            private bool _done;

            public Stream Content { get; } = new Target(folder);

            public Task<string> FinishAsync()
            {
                if (folder.FinishFails)
                {
                    throw new IOException("Android did not finish the file.");
                }

                var number = folder.Saved.Count(file => file.Name.StartsWith(Path.GetFileNameWithoutExtension(name), StringComparison.Ordinal));
                var free = number == 0 ? name : $"{Path.GetFileNameWithoutExtension(name)} ({number}){Path.GetExtension(name)}";
                folder.Saved.Add((free, ((MemoryStream)Content).ToArray()));
                folder.HalfFiles--;
                _done = true;
                return Task.FromResult(free);
            }

            public ValueTask DisposeAsync()
            {
                if (!_done)
                {
                    folder.HalfFiles--;
                    _done = true;
                }

                return ValueTask.CompletedTask;
            }
        }

        private sealed class Target(PretendDownloads folder) : MemoryStream
        {
            private long _written;

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                _written += buffer.Length;
                if (_written > folder.FullAfter)
                {
                    folder.FreeBytes = 0;
                    throw new IOException("No space left on device");
                }

                if (folder.CountOnly is { } count)
                {
                    count(buffer.Length);
                    return ValueTask.CompletedTask;
                }

                return base.WriteAsync(buffer, cancellationToken);
            }
        }
    }

    /// <summary>A body that is made while it is read: a big video, a connection that ends, or one that stops sending.</summary>
    private sealed class MadeUpBody(long size, long endsAfter = long.MaxValue, bool thenHangs = false, Action<int>? sent = null, bool saysItsSize = true) : HttpContent
    {
        protected override bool TryComputeLength(out long length)
        {
            length = size;
            return saysItsSize;
        }

        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new Source(size, endsAfter, thenHangs, sent));

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => throw new InvalidOperationException("The whole file was asked for in memory.");

        private sealed class Source(long size, long endsAfter, bool thenHangs, Action<int>? sent) : MemoryStream
        {
            private readonly CancellationTokenSource _closed = new();
            private long _given;

            protected override void Dispose(bool disposing)
            {
                _closed.Cancel(); // like a closed connection
                base.Dispose(disposing);
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (_given >= endsAfter)
                {
                    using var end = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
                    await Task.Delay(thenHangs ? Timeout.Infinite : 0, end.Token);
                    return thenHangs ? 0 : throw new IOException("unexpected end of stream");
                }

                var count = (int)Math.Min(buffer.Length, Math.Min(size, endsAfter) - _given);
                buffer.Span[..count].Fill(1);
                _given += count;
                sent?.Invoke(count);
                return count;
            }
        }
    }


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

    // ----- The checks before anything is loaded -----

    [Fact]
    public async Task Download_AsksTheServerWhoItIsFirst()
    {
        await _app.SaveServerAsync();
        _app.Server.Log.Clear();

        var outcome = await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.True(outcome.Saved);
        Assert.Equal([Info, File], _app.Server.Log); // one question to server/info, then the file, no token
        Assert.Equal("http://192.168.1.20:5080" + Link, _app.Server.Uris[^1].AbsoluteUri); // the signature part is exactly as the server made it
        var (name, bytes) = Assert.Single(_downloads.Saved);
        Assert.Equal("IMG_1.jpg", name);
        Assert.Equal(Photo, bytes);
    }

    [Fact]
    public async Task Download_FromADifferentServer_SavesNothing()
    {
        await _app.SaveServerAsync(id: ConnectTestApp.OtherServerId); // the app is logged in to another server than the one that answers
        var message = "";
        _app.Trust.DifferentServerFound += text => message = text;

        var outcome = await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.False(outcome.Saved);
        AssertNothingIsLeft();
        Assert.Contains("is not the one you logged in to", outcome.Message);
        Assert.NotEqual("", message); // the app also tells the person (it goes to the Connect page)
        Assert.Equal([Info], _app.Server.Log); // nothing but the question went to it
    }

    [Fact]
    public async Task Download_WhenNobodyAnswers_SavesNothing()
    {
        await _app.SaveServerAsync();
        _app.Server.IsDown = true;

        var outcome = await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.False(outcome.Saved);
        AssertNothingIsLeft();
        Assert.Contains("192.168.1.20", outcome.Message);
    }

    [Fact]
    public async Task EveryDownload_AsksTheServerAgain_EvenWhenTheLastAnswerIsNew()
    {
        // The chain keeps a "yes" for a while; a download does not lean on it.
        await _app.SaveServerAsync();
        var downloader = Downloader();
        await _app.Trust.VerifyAsync(CancellationToken.None); // the app already knows this server is the right one
        _app.Server.Log.Clear();

        await downloader.DownloadAsync(Link, "a.jpg", CancellationToken.None);
        await downloader.DownloadAsync(Link, "b.jpg", CancellationToken.None);

        Assert.Equal([Info, File, Info, File], _app.Server.Log);
        Assert.Equal(2, _downloads.Saved.Count);
    }

    [Fact]
    public async Task ServerSwappedAfterTheLastCheck_GetsNoDownload()
    {
        // A café network hands out the old address to another server while the app still holds an old "yes".
        await _app.SaveServerAsync();
        await _app.Trust.VerifyAsync(CancellationToken.None);
        _app.Server.ServerId = ConnectTestApp.OtherServerId;

        var outcome = await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.False(outcome.Saved);
        AssertNothingIsLeft();
    }

    [Fact]
    public async Task Download_ToAnInternetAddressWithPlainHttp_SavesNothing()
    {
        await _app.SaveServerAsync("http://203.0.113.9:5080/");
        _app.Server.Log.Clear();

        var outcome = await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.False(outcome.Saved);
        AssertNothingIsLeft();
        Assert.Empty(_app.Server.Log); // not even asked
    }

    [Fact]
    public async Task Download_ToAnInternetAddressWithHttps_IsAllowed()
    {
        await _app.SaveServerAsync("https://photos.example.org/");

        var outcome = await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.True(outcome.Saved);
        Assert.Equal("https://photos.example.org" + Link, _app.Server.Uris[^1].AbsoluteUri);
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
    public async Task Download_OfALinkThatIsNotAFileOfTheServer_SavesNothing(string link)
    {
        await _app.SaveServerAsync();
        _app.Server.Log.Clear();

        var outcome = await Downloader().DownloadAsync(link, "IMG_1.jpg", CancellationToken.None);

        Assert.False(outcome.Saved);
        AssertNothingIsLeft();
        Assert.Empty(_app.Server.Log);
    }

    [Fact]
    public async Task Download_WithNoServerChosen_SavesNothing()
    {
        var outcome = await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.False(outcome.Saved);
        AssertNothingIsLeft();
    }

    [Fact]
    public async Task Download_SavesUnderTheCleanedName()
    {
        await _app.SaveServerAsync();

        var outcome = await Downloader().DownloadAsync(Link, "../../Android/data/x:y.jpg", CancellationToken.None);

        Assert.Equal("x_y.jpg", outcome.FileName);
        Assert.Equal("x_y.jpg", _downloads.Saved.Single().Name);
    }

    [Fact]
    public async Task Download_WhenThePhoneRefuses_SaysSoInsteadOfCrashing()
    {
        await _app.SaveServerAsync();
        _downloads.CreateFails = new InvalidOperationException("no Downloads folder");

        var outcome = await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.False(outcome.Saved);
        Assert.Equal(DownloadTexts.CannotSave, outcome.Message);
    }

    // ----- The file itself (task 5.4f) -----

    [Fact]
    public async Task Download_GoesThroughThePinnedConnection()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = key.ExportSubjectPublicKeyInfo();
        _app.Server.EncryptedAt["192.168.1.20:5443"] = publicKey;
        await _app.Connection.SaveAsync(
            new SavedServer(new Uri("https://192.168.1.20:5443/"), FakeServer.DefaultServerId, "Home PC", Convert.ToBase64String(publicKey), Encrypted: true),
            CancellationToken.None);

        Assert.True((await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None)).Saved);
        Assert.All(_app.Server.Uris, uri => Assert.Equal("https", uri.Scheme));

        // Another computer with another key at the same address: nothing is asked and nothing is saved.
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _app.Server.EncryptedAt["192.168.1.20:5443"] = other.ExportSubjectPublicKeyInfo();
        var asked = _app.Server.Uris.Count;

        Assert.False((await Downloader().DownloadAsync(Link, "IMG_2.jpg", CancellationToken.None)).Saved);
        Assert.Equal(asked, _app.Server.Uris.Count);
        Assert.Single(_downloads.Saved);
    }

    [Fact]
    public async Task Download_CarriesNoLogin()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        var withToken = _app.Server.RequestsWithToken;

        await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.Equal(withToken, _app.Server.RequestsWithToken);
    }

    [Fact]
    public async Task BrokenDownload_LeavesNoHalfFile()
    {
        await _app.SaveServerAsync();
        _app.Server.FileAnswer = () => Answer(new MadeUpBody(500_000, endsAfter: 200_000));

        var outcome = await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);

        Assert.Equal(DownloadTexts.Stopped, outcome.Message);
        Assert.Equal(1, _downloads.Created);
        AssertNothingIsLeft();
    }

    [Fact]
    public async Task ServerThatStopsSending_EndsTheDownloadAfterAMinute()
    {
        await _app.SaveServerAsync();
        _app.Server.FileAnswer = () => Answer(new MadeUpBody(500_000, endsAfter: 200_000, thenHangs: true));

        var download = Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);
        for (var i = 0; i < 200 && !download.IsCompleted; i++)
        {
            await Task.Delay(20);
            _app.Clock.Advance(TimeSpan.FromSeconds(10));
        }

        Assert.Equal(DownloadTexts.Stopped, (await download).Message);
        AssertNothingIsLeft();
    }

    [Fact]
    public async Task BigVideo_IsNotKeptInMemory()
    {
        await _app.SaveServerAsync();
        long inMemory = 0, most = 0, written = 0;
        _downloads.CountOnly = count =>
        {
            inMemory -= count;
            written += count;
        };
        _app.Server.FileAnswer = () => Answer(new MadeUpBody(300_000_000, sent: count => most = Math.Max(most, inMemory += count)));

        var outcome = await Downloader().DownloadAsync(Link, "video.mp4", CancellationToken.None);

        Assert.True(outcome.Saved);
        Assert.Equal(300_000_000, written);
        Assert.InRange(most, 1, FileDownloader.PieceSize);
    }

    [Fact]
    public async Task SameName_GetsANumber()
    {
        await _app.SaveServerAsync();
        var downloader = Downloader();

        Assert.Equal("IMG_1.jpg", (await downloader.DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None)).FileName);
        Assert.Equal("IMG_1 (1).jpg", (await downloader.DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None)).FileName); // the name the person is told
    }

    [Fact]
    public async Task NoPlaceOnThePhone_IsSaid()
    {
        await _app.SaveServerAsync();
        _downloads.FreeBytes = 1000;

        Assert.Equal(DownloadTexts.NoRoom(Photo.Length), (await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None)).Message);
        Assert.Equal(0, _downloads.Created);

        _downloads.FreeBytes = 1_000_000_000; // enough at the start, then the camera fills the phone
        _downloads.FullAfter = 100_000;
        Assert.Equal(DownloadTexts.NoRoom(Photo.Length), (await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None)).Message);
        AssertNothingIsLeft();
    }

    [Fact]
    public async Task PhoneCannotFinishTheFile_NothingIsLeft()
    {
        await _app.SaveServerAsync();
        _downloads.FinishFails = true;

        Assert.Equal(DownloadTexts.CannotSave, (await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None)).Message);
        AssertNothingIsLeft();
    }

    [Fact]
    public async Task ErrorAnswer_OrAnswerWithoutASize_IsNotSavedAsAPhoto()
    {
        await _app.SaveServerAsync();
        _app.Server.FileAnswer = () => Answer(new StringContent("not found"), HttpStatusCode.NotFound);
        Assert.Equal(DownloadTexts.NotSent, (await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None)).Message);

        _app.Server.FileAnswer = () => Answer(new MadeUpBody(500, saysItsSize: false));
        Assert.Equal(DownloadTexts.NotSent, (await Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None)).Message);
        AssertNothingIsLeft();
    }

    [Fact]
    public async Task TypedHttpsAddressDuringADownload_TheRestDoesNotComeOverHttp()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await _app.SaveServerAsync();
        _app.Server.FileAnswer = () => Answer(new MadeUpBody(500_000, endsAfter: 200_000, thenHangs: true));
        var download = Downloader().DownloadAsync(Link, "IMG_1.jpg", CancellationToken.None);
        for (var i = 0; i < 200 && _downloads.Created == 0; i++)
        {
            await Task.Delay(20);
        }

        await _app.Connection.SaveAsync(
            new SavedServer(new Uri("https://192.168.1.20:5443/"), FakeServer.DefaultServerId, "Home PC", Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), Encrypted: true),
            CancellationToken.None);

        Assert.Equal(DownloadTexts.Stopped, (await download.WaitAsync(TimeSpan.FromSeconds(10))).Message);
        AssertNothingIsLeft();
    }
}
