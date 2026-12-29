using System.Globalization;
using System.Security.Cryptography;
using ImageMagick;
using ImageMagick.Formats;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>A test file: where it is on this computer, its name, its bytes' fingerprint, whether it has a place (GPS) inside.</summary>
public sealed record TestFile(string LocalPath, string Name, string Sha, long Size, bool HasPlace, bool IsVideo);

public sealed partial class PhoneBackupAccessCheck
{
    private readonly List<TestFile> _testFiles = [];

    // =====================================================================================================================
    // test pictures (made on this computer, pushed with adb, so their OWNER is not the app: Android hides the place of such a photo
    // unless the app asks for the original, which is exactly what has to be proven)
    // =====================================================================================================================

    private static MagickImage MakeImage(int seed, int width, int height)
    {
        var (r, g, b) = OnlineStatusRules.PictureColor(seed);
        var image = new MagickImage(new MagickColor(r, g, b), (uint)width, (uint)height);
        image.AddNoise(NoiseType.Gaussian);
        image.Quality = 90;
        return image;
    }

    private static TestFile Describe(string path, bool hasPlace, bool isVideo)
    {
        var bytes = File.ReadAllBytes(path);
        return new TestFile(path, Path.GetFileName(path), Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length, hasPlace, isVideo);
    }

    /// <summary>A JPEG with the place (52 31' 12" N, 13 24' 18" E) and a date taken inside.</summary>
    private string MakePictureWithPlace(string name, int seed)
    {
        using var image = MakeImage(seed, 1600, 1200);
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.GPSLatitudeRef, "N");
        exif.SetValue(ExifTag.GPSLatitude, [new Rational(52, 1), new Rational(31, 1), new Rational(12, 1)]);
        exif.SetValue(ExifTag.GPSLongitudeRef, "E");
        exif.SetValue(ExifTag.GPSLongitude, [new Rational(13, 1), new Rational(24, 1), new Rational(18, 1)]);
        exif.SetValue(ExifTag.DateTimeOriginal, "2024:05:17 10:20:30");
        image.SetProfile(exif);
        var path = Path.Combine(_tempFolder, name);
        image.Write(path, MagickFormat.Jpeg);
        return path;
    }

    private string MakePictureWithoutPlace(string name, int seed)
    {
        using var image = MakeImage(seed, 1200, 900);
        var path = Path.Combine(_tempFolder, name);
        image.Write(path, MagickFormat.Jpeg);
        return path;
    }

    /// <summary>A one-second video, when FFmpeg is on the PATH (it is optional for the check, like for the server).</summary>
    private async Task<string?> MakeVideoAsync(string name)
    {
        var tools = FfmpegTools.FindOnPath();
        if (tools is null)
        {
            return null;
        }

        var path = Path.Combine(_tempFolder, name);
        await tools.MakeClipAsync(path, 1, 320, 240, turnedBy90: false, _token);
        return File.Exists(path) ? path : null;
    }

    private const string MediaLocationPermission = "android.permission.ACCESS_MEDIA_LOCATION";

    private bool _testFilesPushed;

    /// <summary>Makes the test files and puts them on the phone (once). Their size on the phone must be the size here.</summary>
    private async Task PushTestFilesAsync()
    {
        if (_testFilesPushed)
        {
            return;
        }

        var run = _run;
        _testFiles.Add(Describe(MakePictureWithPlace("PL38-place-1.jpg", 301), hasPlace: true, isVideo: false));
        _testFiles.Add(Describe(MakePictureWithPlace("PL38-place-2.jpg", 302), hasPlace: true, isVideo: false));
        _testFiles.Add(Describe(MakePictureWithoutPlace("PL38-noplace.jpg", 303), hasPlace: false, isVideo: false));
        if (await MakeVideoAsync("PL38-clip.mp4") is { } video)
        {
            _testFiles.Add(Describe(video, hasPlace: false, isVideo: true));
        }
        else
        {
            run.Note("FFmpeg is not on the PATH: no test video (the photo list is judged with pictures only)");
        }

        await _adb.RunAsync(["shell", $"mkdir -p {PhoneFolder}"], _token);
        foreach (var file in _testFiles)
        {
            await _adb.RunAsync(["push", file.LocalPath, $"{PhoneFolder}/{file.Name}"], _token);
            _phoneFiles.Add($"{PhoneFolder}/{file.Name}");
            var onPhone = (await _adb.RunAsync(["shell", $"stat -c %s {PhoneFolder}/{file.Name}"], _token)).Trim();
            run.Check(onPhone == file.Size.ToString(CultureInfo.InvariantCulture), $"The test file {file.Name} is on the phone with its size ({file.Size:N0} bytes{(file.HasPlace ? ", with a place inside" : "")})");

            // Tell Android about the new file (the media scanner) so it is in the photo list, and the system photo picker can show it.
            await _adb.RunAsync(["shell", "am", "broadcast", "-a", "android.intent.action.MEDIA_SCANNER_SCAN_FILE", "-d", $"file://{PhoneFolder}/{file.Name}"], _token);
        }

        _testFilesPushed = true;
    }

    // =====================================================================================================================
    // the Debug media page: one command, one answer
    // =====================================================================================================================

    private async Task OpenMediaPageAsync()
    {
        if (_native)
        {
            return; // no page: the commands come by broadcast
        }

        await _d.Page.EvaluateAsync("() => Blazor.navigateTo('media-test')");
        if (!await _d.WaitAsync("media-command-result", 30))
        {
            throw new VisualCheckException("The Debug media page did not open (no media-command-result on the page).");
        }
    }

    /// <summary>Types one command, taps "Do" with a real finger, waits until the page says it ended and gives the answer.</summary>
    private async Task<MediaAnswer> CommandAsync(string command, TimeSpan? timeout = null)
    {
        if (_native)
        {
            return await NativeCommandAsync(command, timeout);
        }

        var page = _d.Page;
        async Task<(int Count, string Text, bool Busy)> ReadAsync()
        {
            var e = await page.EvaluateAsync<System.Text.Json.JsonElement>("() => { const e = document.querySelector('[data-testid=media-command-result]'); return e ? { count: parseInt(e.dataset.count || '0'), text: e.dataset.text || '', busy: e.dataset.busy === 'true' } : null; }");
            return e.ValueKind == System.Text.Json.JsonValueKind.Object
                ? (e.GetProperty("count").GetInt32(), e.GetProperty("text").GetString() ?? "", e.GetProperty("busy").GetBoolean())
                : (0, "", false);
        }

        var before = (await ReadAsync()).Count;
        await page.FillAsync("[data-testid=media-command]", command);
        await _d.TapAsync("[data-testid=media-do]");

        var stop = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(60));
        while (true)
        {
            var (count, text, busy) = await ReadAsync();
            if (count > before && !busy)
            {
                var answer = MediaAnswer.Parse(text);
                _run.Note($"> {command}  =>  {text}");
                return answer;
            }

            if (DateTime.UtcNow > stop)
            {
                throw new VisualCheckException($"The command \"{command}\" did not end in time (the page says: {text}).");
            }

            await Task.Delay(500, _token);
        }
    }

    // =====================================================================================================================
    // A4: the real photo list
    // =====================================================================================================================

    private async Task StepA4MediaAsync()
    {
        var run = _run;
        run.Note("---- A4. The real photo list (MediaStore) ----");
        await PushTestFilesAsync();
        await OpenMediaPageAsync();

        var pendingMade = false;
        try
        {
            var permissions = _native ? (await CommandAsync("permissions")).Text : await _d.Page.EvaluateAsync<string>("() => document.querySelector('[data-testid=media-permissions]')?.textContent ?? ''");
            run.Check(permissions.Contains("photos=All", StringComparison.Ordinal) && permissions.Contains("location=True", StringComparison.Ordinal), $"A4. The app has the permissions it needs ({permissions})");

            // Android is told about each file by the app itself too (the same call a person's gallery app makes), then the list is read.
            foreach (var file in _testFiles)
            {
                var indexed = await CommandAsync($"index {PhoneFolder}/{file.Name}");
                run.Check(!indexed.Problem && indexed.Word == "indexed", $"A4. Android has {file.Name} in its photo list now");
            }

            var scan = await CommandAsync("scan");
            run.Check(scan.Word == "scan" && scan.Number("total") >= _testFiles.Count, $"A4. The photo list has {scan.Number("total")} items ({scan.Number("images")} pictures, {scan.Number("videos")} videos, {scan.Number("pending")} still being written) in {scan.Number("ms")} ms");
            run.Check(scan["volumes"].Split(',').Contains("external_primary"), $"A4. The list covers the volumes: {scan["volumes"]}");
            run.Check(scan.Flag("reads-originals"), "A4. The app says it reads ORIGINALS (the photo location permission is there)");

            // Every test file: its row says what the PC knows about the file.
            var ids = new Dictionary<string, string>();
            foreach (var file in _testFiles)
            {
                var found = await CommandAsync($"find {file.Name}");
                if (found.Word != "found")
                {
                    run.Check(false, $"A4. {file.Name} is in the photo list ({found.Text})");
                    continue;
                }

                ids[file.Name] = found["id"];
                run.Check(found.Number("size") == file.Size && found["id"].StartsWith("external_primary/", StringComparison.Ordinal) && found["pending"] == "false",
                    $"A4. {file.Name}: id {found["id"]}, size {found.Number("size"):N0} = the real size, not pending, {found["mime"]}");
                run.Check(found["mime"] == (file.IsVideo ? "video/mp4" : "image/jpeg"), $"A4. {file.Name}: the type is {found["mime"]}");
                run.Check(found["folder"] == "DCIM/PL-check-3-8/" && found["camera"] == "false", $"A4. {file.Name}: the list says its folder is {found["folder"]}, which is not a camera folder");
                run.Check(_api < 30 || found["gen"] != "none", $"A4. {file.Name}: Android gives a generation number ({found["gen"]})");
                var modified = DateTimeOffset.FromUnixTimeMilliseconds(found.Number("modified"));
                run.Check(Math.Abs((DateTimeOffset.UtcNow - modified).TotalHours) < 24, $"A4. {file.Name}: the modified date is today's ({modified:u})");
                if (file.Name == "PL38-place-1.jpg")
                {
                    // The date taken comes from the picture's own date (2024-05-17 10:20:30, in the phone's time zone: allow a day).
                    var taken = found["taken"] == "none" ? (DateTimeOffset?)null : DateTimeOffset.FromUnixTimeMilliseconds(found.Number("taken"));
                    // Android fills the date taken from the picture's own date only on some phones (the Oppo's scanner leaves it empty for a file that was pushed).
                    // The app must read it when it is there and cope when it is not (the server reads the real date from the file's own EXIF).
                    if (taken is { } t)
                    {
                        run.Check(Math.Abs((t - new DateTimeOffset(2024, 5, 17, 10, 20, 30, TimeSpan.Zero)).TotalHours) < 24, $"A4. {file.Name}: the date taken is the picture's own ({t:u})");
                    }
                    else
                    {
                        run.Note($"A4. {file.Name}: this phone's media scanner gave no date taken (the app shows it as 'unknown'; the server reads the date from the file itself)");
                    }
                }
            }

            // The original, byte for byte, with the place; the same from an offset.
            foreach (var file in _testFiles.Where(f => ids.ContainsKey(f.Name)))
            {
                var id = ids[file.Name];
                var original = await CommandAsync($"read {id} original");
                run.Check(original.Word == "read" && original["sha"] == file.Sha && original.Number("bytes") == file.Size,
                    $"A4. {file.Name}: read as the ORIGINAL it is byte-identical to the file on this computer ({original.Number("bytes"):N0} bytes, same SHA-256)");
                if (!file.IsVideo)
                {
                    run.Check(original.Flag("gps") == file.HasPlace, $"A4. {file.Name}: the place {(file.HasPlace ? "is" : "is not")} in the bytes it gives (as the file on this computer)");
                }

                if (file.HasPlace && !file.IsVideo)
                {
                    // The negative control: the same item opened WITHOUT asking for the original. Android then cuts the place out. If it did not, the proof above would prove nothing.
                    var plain = await CommandAsync($"read {id} plain");
                    // Android hides the place from an app that has no permission for it. When the app HAS the permission, some phones (the Oppo) give the place even
                    // without the original request: then the bytes are the same and this proves nothing, so it is only noted here. The real negative control is step A5.
                    if (plain.Word == "read" && plain["sha"] != file.Sha)
                    {
                        run.Check(!plain.Flag("gps"), $"A4. {file.Name}: read WITHOUT asking for the original, Android cut the place out (what the original request avoids)");
                    }
                    else
                    {
                        run.Note($"A4. {file.Name}: read without asking for the original, this phone gives the same bytes (it does not cut the place from an app that holds the permission); the real negative control is A5");
                    }
                }

                if (file == _testFiles[0])
                {
                    var offset = file.Size / 3;
                    var tail = await CommandAsync($"read {id} original {offset}");
                    var wanted = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file.LocalPath).AsSpan((int)offset)));
                    run.Check(tail.Word == "read" && tail.Number("bytes") == file.Size - offset && tail["sha"] == wanted, $"A4. {file.Name}: a read from byte {offset:N0} gives exactly the rest of the file (so an upload can resume without reading the start again)");
                }
            }

            // An item that is still being written (a video being recorded) is listed on purpose.
            var made = await CommandAsync("pending-create PL38-pending.jpg 64");
            pendingMade = !made.Problem;
            run.Check(made.Word == "created", "A4. An item that is still being written is created for the test");
            var pending = await CommandAsync("find PL38-pending.jpg");
            run.Check(pending.Word == "found" && pending.Flag("pending"), $"A4. The item that is still being written IS in the list, marked pending ({pending.Text})");
            var scanWithPending = await CommandAsync("scan");
            run.Check(scanWithPending.Number("pending") >= 1, $"A4. The scan counts it as pending ({scanWithPending.Number("pending")}); the engine skips these");
            var finished = await CommandAsync("pending-done PL38-pending.jpg");
            run.Check(finished.Word == "finished" && finished.Number("rows") == 1, "A4. The item is finished (no longer pending)");
            var done = await CommandAsync("find PL38-pending.jpg");
            run.Check(done.Word == "found" && !done.Flag("pending"), $"A4. After that it is listed as not pending ({done.Text})");
            if (_api >= 30 && pending.Word == "found" && done.Word == "found")
            {
                run.Check(pending["gen"] != done["gen"], $"A4. Its generation number changed when it was finished ({pending["gen"]} to {done["gen"]}): a change is noticed");
            }

            // The audit: is the size of every item in the list the size of the file we get? (a stale size would say "the file changed" for ever)
            var audit = await CommandAsync("audit", TimeSpan.FromMinutes(5));
            run.Note($"A4. audit: {audit.Text}");
            run.Check(audit.Word == "audit" && audit.Number("different") == 0, $"A4. Audit: of {audit.Number("items")} items, {audit.Number("equal")} have the size the list says, {audit.Number("different")} differ, {audit.Number("unreadable")} cannot be read ({audit.Number("ms")} ms)");
            run.Check(audit.Number("unreadable") == 0, "A4. Audit: every item can be opened as an original");
            if (!_native)
            {
                await _d.ShotAsync("A4-media-page");
            }
        }
        finally
        {
            if (pendingMade)
            {
                var deleted = await CommandAsync("delete-owned PL38-pending.jpg");
                _run.Check(deleted.Number("rows") == 1, "A4. The test item is deleted");
            }

            await DeleteTestFilesAsync();
        }
    }

    /// <summary>The test files are deleted and their rows leave the list: the check proves it with the list itself.</summary>
    private async Task DeleteTestFilesAsync()
    {
        var run = _run;
        foreach (var path in _phoneFiles.ToList())
        {
            await _adb.RunAsync(["shell", $"rm -f {path}"], _token);
        }

        if (_native || (_d.HasPage && await _d.ExistsAsync("media-command-result")))
        {
            foreach (var path in _phoneFiles.ToList())
            {
                await CommandAsync($"index {path}"); // Android looks at the path, finds no file, and drops the row
            }

            foreach (var file in _testFiles)
            {
                var gone = await CommandAsync($"find {file.Name}");
                run.Check(gone.Word == "notfound", $"A4. {file.Name} is deleted from the phone and from its photo list ({gone.Word})");
            }

            var pending = await CommandAsync("find PL38-pending.jpg");
            run.Check(pending.Word == "notfound", "A4. The test item is gone from the photo list too");
        }

        _phoneFiles.Clear();
        _testFiles.Clear();
        _testFilesPushed = false;
    }

    // =====================================================================================================================
    // A5 (emulator): the photo location is taken away
    // =====================================================================================================================

    private async Task StepA5LocationTakenAwayAsync()
    {
        var run = _run;
        run.Note("---- A5. The photo location is taken away (the shell can do that on the emulator) ----");
        await PushTestFilesAsync();
        await _adb.RunAsync(["shell", "pm", "revoke", PhoneApp.PackageId, MediaLocationPermission], _token);

        // Android ends the app's process when a permission is taken away: start it again, like a person would.
        await Task.Delay(2000, _token);
        if (!_native)
        {
            await _d.CloseViewAsync();
            await _app.StopAsync(_token);
            await _d.StartAppAsync();
            await _d.WaitAsync("tab-photos", 30);
        }
        await OpenMediaPageAsync();

        var scan = await CommandAsync("scan");
        run.Check(scan.Word == "scan" && !scan.Flag("reads-originals"), "A5. Without the photo location the app says it does NOT read originals (backup refuses to start)");
        var found = await CommandAsync($"find {_testFiles[0].Name}");
        if (found.Word == "found")
        {
            var read = await CommandAsync($"read {found["id"]} original");
            run.Check(read.Text.StartsWith("FAILED", StringComparison.Ordinal) && read.Text.Contains("UnauthorizedAccess", StringComparison.Ordinal), $"A5. Reading an original without the permission fails and says so ({read.Text[..Math.Min(100, read.Text.Length)]})");
        }
        else
        {
            run.Check(false, $"A5. {_testFiles[0].Name} is in the photo list ({found.Text})");
        }

        if (!_native)
        {
            await OpenSetupScreenAfterBackAsync();
            var view = await ReadSetupAsync();
            run.Check(!view.Ready && view.Row("location").State == "Not allowed", $"A5. The Set up backup screen says the location is not allowed again ({view})");
        }

        await _adb.RunAsync(["shell", "pm", "grant", PhoneApp.PackageId, MediaLocationPermission], _token);
        await Task.Delay(2000, _token);
        if (!_native)
        {
            await _d.CloseViewAsync();
            await _app.StopAsync(_token);
            await _d.StartAppAsync();
            await _d.WaitAsync("tab-photos", 30);
        }
        await OpenMediaPageAsync();
        var back = await CommandAsync("scan");
        run.Check(back.Flag("reads-originals"), "A5. With the permission given back, originals are read again");
        await DeleteTestFilesAsync();
    }

    private async Task OpenSetupScreenAfterBackAsync()
    {
        await _d.Page.EvaluateAsync("() => Blazor.navigateTo('backup-setup')");
        if (!await _d.WaitAsync("setup-title", 20))
        {
            throw new VisualCheckException("The Set up backup screen did not open.");
        }
    }
}
