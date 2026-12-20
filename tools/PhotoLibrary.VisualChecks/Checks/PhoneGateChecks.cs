using System.Globalization;
using System.Security.Cryptography;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// The settings of the Phase 3 gate helpers (task 3.9a). Every one but PL_GATE_PHOTOS has a default for the real gate; the names are for a
/// small test run.
/// </summary>
internal static class GateSettings
{
    /// <summary>The variable that names the test library on this PC. It has NO default (owner's decision, 2026-12-20).</summary>
    public const string PhotosVariable = "PL_GATE_PHOTOS";

    private static string? Text(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;

    private static long Number(string name, long fallback) =>
        long.TryParse(Text(name), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    /// <summary>The test library on this PC (PL_GATE_PHOTOS, required).</summary>
    /// <exception cref="VisualCheckException">PL_GATE_PHOTOS is not set.</exception>
    public static string PhotosFolder => PhotosFolderFrom(Text(PhotosVariable));

    /// <summary>
    /// The test library from the value of PL_GATE_PHOTOS. The test photos are the owner's own folder, which may be moved or deleted
    /// any time, so there is no default: without the variable the helper stops with a clear message.
    /// </summary>
    public static string PhotosFolderFrom(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new VisualCheckException(
                $"Set {PhotosVariable} to the folder with your test photos and videos first (in PowerShell: $env:{PhotosVariable} = '<your test photo folder>'). " +
                "The gate helpers 3.9-seed and 3.9-proof have no default folder.")
            : Path.GetFullPath(value.Trim());

    /// <summary>The most big videos (PL_GATE_BIG_COUNT, default 8) and the size of each (PL_GATE_BIG_MB, default 3072).</summary>
    public static int BigCount => (int)Number("PL_GATE_BIG_COUNT", 8);

    public static long BigBytes => Number("PL_GATE_BIG_MB", 3072) * 1024 * 1024;

    /// <summary>The video that must end in "Too big" (PL_GATE_TOOBIG_MB, default 4097: just over the 4,096 MB limit).</summary>
    public static long TooBigBytes => Number("PL_GATE_TOOBIG_MB", 4097) * 1024 * 1024;

    /// <summary>How much of the phone must stay free (PL_GATE_KEEP_FREE_GB, default 10).</summary>
    public static long KeepFreeBytes => Number("PL_GATE_KEEP_FREE_GB", 10) * 1024 * 1024 * 1024;

    /// <summary>The gate server's storage folder, only to READ its logs (PL_GATE_STORAGE, default <c>&lt;repo&gt;\.local\gate3\storage</c>).</summary>
    public static string GateStorage => Text("PL_GATE_STORAGE") ?? LocalFolders.GateStorage;

    /// <summary>The phone's camera folder, for the proof of real camera files (PL_GATE_CAMERA_DIR).</summary>
    public static string CameraFolder => Text("PL_GATE_CAMERA_DIR") ?? "/sdcard/DCIM/Camera";
}

/// <summary>
/// <c>--check 3.9-seed</c> (task 3.9a): puts the Phase 3 gate library on the phone. All of the test library into <c>/sdcard/DCIM/PL-gate</c>
/// (byte for byte), and into <c>/sdcard/DCIM/PL-gate-big</c> the big made-up videos (as many as fit so that at least 10 GB stays free, at most 8 of
/// 3 GB) and one made-up video just over 4,096 MB (it must end in "Too big"). Then Android's media scan. It only writes into those two folders on the
/// phone and reads the test library; it never touches the server or the dev library.
/// </summary>
public sealed class GateSeedCheck : IVisualCheck
{
    public string Name => "3.9-seed";

    public string Description => "Phase 3 gate helper: puts the test library and the big made-up videos on the phone (only the folders PL-gate and PL-gate-big)";

    public bool NeedsLogin => false;

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        var photos = GateSettings.PhotosFolder; // first: without PL_GATE_PHOTOS it stops before it touches the phone
        var adb = await Adb.ConnectAsync(Environment.GetEnvironmentVariable("ANDROID_HOME"), run.Device, cancellationToken);
        run.Check(Directory.Exists(photos), $"The test library exists on this PC ({photos})");
        if (!Directory.Exists(photos))
        {
            return;
        }

        var files = Directory.EnumerateFiles(photos, "*", SearchOption.AllDirectories).ToList();
        var photosBytes = files.Sum(file => new FileInfo(file).Length);
        run.Note($"test library: {files.Count} files, {photosBytes / 1048576.0:0} MB");

        var existing = await adb.RunAsync(["shell", $"ls -d {GateRules.PhotosFolder} {GateRules.BigFolder} 2>/dev/null; true"], cancellationToken);
        run.Check(string.IsNullOrWhiteSpace(existing), "The phone has no gate folders yet (run 3.9-unseed first if it has)");
        if (!string.IsNullOrWhiteSpace(existing))
        {
            return;
        }

        var ffmpeg = FfmpegTools.FindOnPath();
        run.Check(ffmpeg is not null, "ffmpeg is on the PATH (it makes the small real clip that every made-up video starts with)");
        if (ffmpeg is null)
        {
            return;
        }

        var free = GateRules.FreeBytes(await adb.RunAsync(["shell", "df", "-k", "/sdcard"], cancellationToken));
        run.Check(free is not null, "The phone's free space can be read");
        if (free is null)
        {
            return;
        }

        var plan = GateRules.ChoosePlan(free.Value, photosBytes, GateSettings.TooBigBytes, GateSettings.BigBytes, GateSettings.BigCount, GateSettings.KeepFreeBytes);
        run.Note($"free space on the phone before: {free / 1073741824.0:0.0} GB");
        run.Check(plan is not null, $"There is room for the test library, the too-big video and at least one big video ({GateSettings.BigBytes / 1048576} MB) and {GateSettings.KeepFreeBytes / 1073741824.0:0.#} GB stays free");
        if (plan is null)
        {
            return;
        }

        run.Note($"big videos chosen: {plan.BigVideos} of at most {GateSettings.BigCount}; about {plan.BytesPutOnPhone / 1073741824.0:0.0} GB will be put on the phone, about {plan.FreeAfterBytes / 1073741824.0:0.0} GB stays free");

        // 1. The test library, byte for byte (adb push keeps the file dates).
        await adb.RunAsync(["shell", "mkdir", "-p", GateRules.PhotosFolder, GateRules.BigFolder], cancellationToken);
        await adb.RunAsync(["push", Path.Combine(photos, "."), GateRules.PhotosFolder + "/"], cancellationToken);

        // 2. The made-up videos: a tiny real clip + a "free" box that the phone fills with random bytes.
        var work = Path.Combine(run.OutputFolder, "gate-work");
        Directory.CreateDirectory(work);
        var clip = Path.Combine(work, "clip.mp4");
        await ffmpeg.MakeClipAsync(clip, 2, 320, 240, turnedBy90: false, cancellationToken);
        var clipBytes = await File.ReadAllBytesAsync(clip, cancellationToken);
        var names = new List<(string Name, long Bytes)> { ("PL-gate-too-big.mp4", GateSettings.TooBigBytes) };
        names.AddRange(Enumerable.Range(1, plan.BigVideos).Select(i => ($"PL-gate-big-{i:00}.mp4", GateSettings.BigBytes)));
        try
        {
            var tag = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() << 8;
            foreach (var (name, bytes) in names)
            {
                var start = GateRules.VideoStart(clipBytes, bytes, tag++);
                var local = Path.Combine(work, name);
                await File.WriteAllBytesAsync(local, start, cancellationToken);
                var phone = $"{GateRules.BigFolder}/{name}";
                await adb.RunAsync(["push", local, phone], cancellationToken);

                // The rest of the "free" box: random bytes, written on the phone (no 24 GB over the cable). 1 MiB blocks.
                var rest = bytes - start.Length;
                await adb.RunAsync(["shell", $"dd if=/dev/urandom bs=1048576 count={rest / 1048576} >> {phone} 2>/dev/null; head -c {rest % 1048576} /dev/urandom >> {phone}"], cancellationToken);
                var size = (await adb.RunAsync(["shell", "stat", "-c", "%s", phone], cancellationToken)).Trim();
                run.Check(size == bytes.ToString(CultureInfo.InvariantCulture), $"{name} on the phone is {bytes} bytes (it is {size})");
                File.Delete(local);
            }
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }

        // 3. Android's media scan, so the photos and videos are in the phone's list.
        await adb.RunAsync(["shell", "for f in " + GateRules.PhotosFolder + "/* " + GateRules.BigFolder + "/*; do am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d file://$f >/dev/null; done"], cancellationToken);

        var pushed = (await adb.RunAsync(["shell", $"ls {GateRules.PhotosFolder} | wc -l"], cancellationToken)).Trim();
        run.Check(pushed == files.Count.ToString(CultureInfo.InvariantCulture), $"All {files.Count} files of the test library are on the phone (it has {pushed})");

        // The count below must be the REAL one: wait until Android's media scan has listed every gate file and the numbers stopped changing
        // (the first gate run printed 626 while the scan was still running; the phone really had 669).
        await WaitForMediaScanAsync(run, adb, files.Count + 1 + plan.BigVideos, cancellationToken);

        var after = GateRules.FreeBytes(await adb.RunAsync(["shell", "df", "-k", "/sdcard"], cancellationToken));
        run.Note($"free space on the phone after: {after / 1073741824.0:0.0} GB (at least {GateSettings.KeepFreeBytes / 1073741824.0:0.#} GB wanted)");
        run.Check(after >= GateSettings.KeepFreeBytes, "At least the wanted free space is left");
        var count = await GateProofCheck.PhoneCountAsync(adb, cancellationToken);
        run.Note($"WRITE THIS DOWN, the phone's own count now (photos + videos, all of the phone, not only the gate folders): {count.Photos} photos, {count.Videos} videos, {count.Bytes / 1048576.0:0} MB");
        run.Note($"the gate library: {files.Count} test files + 1 too-big video + {plan.BigVideos} big videos; 'Too big' must show {GateSettings.TooBigBytes / 1048576} MB video");
    }

    /// <summary>
    /// Waits (at most <see cref="ScanWaitLimit"/>) until every gate file is in the phone's media list and the numbers are the same for
    /// three readings in a row. A copy of a file may stay "being written" for good: it is listed as such and does not hold the wait.
    /// </summary>
    internal static async Task WaitForMediaScanAsync(CheckRun run, Adb adb, int expectedFiles, CancellationToken cancellationToken)
    {
        var sdk = int.Parse((await adb.RunAsync(["shell", "getprop", "ro.build.version.sdk"], cancellationToken)).Trim(), CultureInfo.InvariantCulture);
        var readings = new List<GateRules.GateMediaCount>();
        var started = DateTime.UtcNow;
        while (true)
        {
            var count = GateRules.GateMediaCount.Empty;
            foreach (var kind in new[] { "images", "video" })
            {
                var answer = await adb.RunAsync(["shell", "content", "query", "--uri", $"content://media/external/{kind}/media", "--projection", "_size:is_pending:relative_path", .. sdk >= 30 ? new[] { "--where", "'is_trashed=0'" } : []], cancellationToken);
                count += GateRules.GateFolderRows(answer);
            }

            readings.Add(count);
            if (GateRules.MediaScanFinished(readings, expectedFiles))
            {
                run.Note($"Android's media scan has finished: {count.Listed} gate files listed, {count.Pending} still marked as being written (of {expectedFiles})");
                return;
            }

            if (DateTime.UtcNow - started > ScanWaitLimit)
            {
                run.Check(false, $"Android's media scan finished within {ScanWaitLimit.TotalMinutes:0} minutes (listed {count.Listed}, being written {count.Pending}, expected {expectedFiles}): the count below may be too low");
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
        }
    }

    private static readonly TimeSpan ScanWaitLimit = TimeSpan.FromMinutes(15);
}

/// <summary>
/// <c>--check 3.9-unseed</c> (task 3.9a): takes the gate library off the phone again. It deletes ONLY the two folders of <c>3.9-seed</c>
/// (<c>/sdcard/DCIM/PL-gate</c> and <c>/sdcard/DCIM/PL-gate-big</c>), never a bare DCIM and never the camera folder, and tells Android's media scan
/// about it. The photos stay on the gate server.
/// </summary>
public sealed class GateUnseedCheck : IVisualCheck
{
    public string Name => "3.9-unseed";

    public string Description => "Phase 3 gate helper: deletes the gate library from the phone (only the folders PL-gate and PL-gate-big)";

    public bool NeedsLogin => false;

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        var adb = await Adb.ConnectAsync(Environment.GetEnvironmentVariable("ANDROID_HOME"), run.Device, cancellationToken);
        foreach (var folder in new[] { GateRules.PhotosFolder, GateRules.BigFolder })
        {
            var files = (await adb.RunAsync(["shell", $"ls {folder} 2>/dev/null"], cancellationToken)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            // Tell the media scan about every file first (a deleted file's scan removes it from the phone's list), then delete the folder.
            await adb.RunAsync(["shell", $"rm -rf {folder}"], cancellationToken);
            foreach (var chunk in files.Chunk(100))
            {
                var commands = string.Join("; ", chunk.Select(name => $"am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d 'file://{folder}/{name}' >/dev/null"));
                await adb.RunAsync(["shell", commands], cancellationToken);
            }

            var left = await adb.RunAsync(["shell", $"ls -d {folder} 2>/dev/null; true"], cancellationToken);
            run.Check(string.IsNullOrWhiteSpace(left), $"{folder} is gone from the phone ({files.Length} files)");
        }

        var count = await GateProofCheck.PhoneCountAsync(adb, cancellationToken);
        run.Note($"the phone's own count now: {count.Photos} photos, {count.Videos} videos, {count.Bytes / 1048576.0:0} MB");
    }
}

/// <summary>
/// <c>--check 3.9-proof</c> (task 3.9a): READ ONLY. Counts and proof for the Phase 3 gate, run at the marked points of the hand tests and once
/// at the end: <c>--server</c> is the gate server and the login (PL_DEV_USER / PL_DEV_PASSWORD) must be its admin. It asks the phone for its own
/// count, reads the counts of the Release Backup tab (when it is on the screen), asks the server which of the test library's files and the camera
/// files it does NOT have (0 missing = every original arrived byte for byte, with its place and date), and reads the server's log for the proof that
/// stopped uploads went on from their place. It changes nothing on the server, the phone or the library.
/// </summary>
public sealed class GateProofCheck : IVisualCheck
{
    public string Name => "3.9-proof";

    public string Description => "Phase 3 gate helper (read only): the phone's count, the Backup tab, what the server is missing, and the upload resume proof from the log";

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        var photos = GateSettings.PhotosFolder; // first: without PL_GATE_PHOTOS it stops before it reads anything
        var adb = await Adb.ConnectAsync(Environment.GetEnvironmentVariable("ANDROID_HOME"), run.Device, cancellationToken);

        // 1. The phone's own count.
        var phone = await PhoneCountAsync(adb, cancellationToken);
        run.Note($"PHONE: {phone.Photos} photos + {phone.Videos} videos = {phone.Total} items, {phone.Bytes / 1048576.0:0} MB (items still being written are left out)");

        // 2. The Backup tab of the app (the Release app can only be read with uiautomator). Only when the tab is on the screen.
        var xml = await adb.RunAsync(["exec-out", "uiautomator", "dump", "/dev/tty"], cancellationToken);
        var tab = GateRules.BackupTabCounts(ScreenNodes.Parse(xml));
        if (tab.Count == 0)
        {
            run.Note("APP: the Backup tab is not on the screen (open it, then run this again to read its counts)");
        }
        else
        {
            run.Note("APP (Backup tab): " + string.Join(", ", tab.Select(pair => $"{pair.Key} {pair.Value}")));
            var sum = tab.Where(pair => pair.Key is "Backed up" or "Too big" or "Not accepted" or "Deleted on the server" or "Waiting" or "Still being written").Sum(pair => pair.Value);
            run.Check(sum == phone.Total, $"The tab's counts add up to the phone's count ({sum} and {phone.Total}; Backed up + Waiting + Not accepted + Too big + Deleted on the server + Still being written)");
        }

        // 3. The server.
        var report = await (await DevApi.LoginAsAdminAsync(run.Server, run.Credentials, cancellationToken)).GetLibraryReportAsync(cancellationToken);
        run.Note($"SERVER: {report.Assets} items ({report.Photos} photos, {report.Videos} videos), {report.FilesInLibrary} files, {report.DuplicateHashes} duplicates, {report.RowsWithoutFile} rows without file, {report.DeletedFingerprints} fingerprints of items deleted forever, {report.PhotosFailed + report.VideosFailed} failed posters");
        run.Check(report.DuplicateHashes == 0 && report.RowsWithoutFile == 0 && report.FilesWithoutRow == 0, "The server's library is healthy (no duplicates, no row without a file, no file without a row)");

        var testFiles = Directory.Exists(photos)
            ? Directory.EnumerateFiles(photos, "*", SearchOption.AllDirectories).ToList()
            : [];
        run.Check(testFiles.Count > 0, $"The test library is on this PC ({photos}: {testFiles.Count} files)");
        var localHashes = new List<(string Hash, string Name)>();
        foreach (var file in testFiles)
        {
            localHashes.Add((await HashAsync(file, cancellationToken), Path.GetFileName(file)));
        }

        await ReportMissingAsync(run, api, "Test library", localHashes, cancellationToken);

        var camera = GateRules.Sha256Lines(await adb.RunAsync(["shell", $"sha256sum {GateSettings.CameraFolder}/* 2>/dev/null; true"], cancellationToken));
        run.Note($"CAMERA: {camera.Count} files in {GateSettings.CameraFolder}");
        await ReportMissingAsync(run, api, "Camera files", camera.Select(c => (c.Hash, c.FileName)).ToList(), cancellationToken);
        run.Note($"distinct files in the test library: {localHashes.Select(h => h.Hash).Distinct().Count()} of {localHashes.Count} (an exact copy counts once on the server)");

        // 4. The server's log: stopped uploads must go on, not start again.
        var logs = Path.Combine(GateSettings.GateStorage, "logs");
        if (!Directory.Exists(logs))
        {
            run.Check(false, $"The gate server's log folder exists ({logs}; set PL_GATE_STORAGE if the gate storage is somewhere else)");
            return;
        }

        var lines = new List<string>();
        foreach (var file in Directory.EnumerateFiles(logs, "photolibrary-*.log").OrderBy(f => f, StringComparer.Ordinal))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                lines.Add(line);
            }
        }

        var log = GateRules.UploadLog(lines);
        run.Note($"LOG: {log.Starts} uploads started (POST), {log.Heads} HEAD, {log.Patches} PATCH, {log.Saved} files saved, {log.NotSaved} not saved (already there / deleted forever)");
        // Only REAL resumes: a HEAD after the upload was quiet for at least GateRules.ResumeQuietSeconds. The routine HEAD after the first chunk is left out.
        run.Note($"LOG: {log.Resumed.Count} real resumes (an upload quiet for {GateRules.ResumeQuietSeconds:0}+ seconds, then asked where it stood)");
        foreach (var resumed in log.Resumed)
        {
            run.Note($"LOG: upload {resumed.UploadId} went on from byte {resumed.Offset:N0} after {resumed.QuietSeconds:0} s of quiet");
        }

        run.Note("LOG: an upload that started again from 0 shows as an extra start: starts minus saved minus not saved should be only the uploads still open or refused (too big, not accepted)");
    }

    /// <summary>The phone's own count of photos and videos (not the ones still being written), from the media list.</summary>
    internal static async Task<PhoneMediaCount> PhoneCountAsync(Adb adb, CancellationToken cancellationToken)
    {
        var sdk = int.Parse((await adb.RunAsync(["shell", "getprop", "ro.build.version.sdk"], cancellationToken)).Trim(), CultureInfo.InvariantCulture);
        var where = sdk >= 30 ? "is_pending=0 AND is_trashed=0" : "is_pending=0";
        var images = GateRules.MediaRows(await adb.RunAsync(["shell", "content", "query", "--uri", "content://media/external/images/media", "--projection", "_size:is_pending", "--where", $"'{where}'"], cancellationToken));
        var videos = GateRules.MediaRows(await adb.RunAsync(["shell", "content", "query", "--uri", "content://media/external/video/media", "--projection", "_size:is_pending", "--where", $"'{where}'"], cancellationToken));
        return new PhoneMediaCount(images.Count, videos.Count, images.Bytes + videos.Bytes);
    }

    private static async Task ReportMissingAsync(CheckRun run, DevApi api, string what, IReadOnlyList<(string Hash, string Name)> files, CancellationToken cancellationToken)
    {
        var byHash = files.GroupBy(f => f.Hash).ToDictionary(g => g.Key, g => g.First().Name);
        var missing = new List<string>();
        var deleted = new List<string>();
        foreach (var chunk in byHash.Keys.Chunk(200))
        {
            var answer = await api.CheckAssetsAsync(chunk, cancellationToken);
            missing.AddRange(answer.Missing);
            deleted.AddRange(answer.DeletedOnServer);
        }

        foreach (var hash in missing.Take(20))
        {
            run.Note($"MISSING on the server: {byHash[hash]} ({hash[..12]}...)");
        }

        foreach (var hash in deleted.Take(20))
        {
            run.Note($"deleted forever on the server (on purpose, not missing): {byHash[hash]}");
        }

        run.Check(missing.Count == 0, $"{what}: 0 missing on the server ({byHash.Count} different files checked, {missing.Count} missing, {deleted.Count} deleted forever on purpose)");
    }

    private static async Task<string> HashAsync(string file, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
    }
}
