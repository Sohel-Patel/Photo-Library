using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

public sealed partial class PhoneBackupEngineCheck
{
    private const long Mb = 1024 * 1024;

    // PL_CHECK_37_STEPS=4,5 runs only those steps (for hunting a failure; a formal run has no such variable).
    private static bool Wants(int step) =>
        Environment.GetEnvironmentVariable("PL_CHECK_37_STEPS") is not { Length: > 0 } || AsksFor(step);

    // The step is named in PL_CHECK_37_STEPS. An emulator runs step 9 only then (task 5.2c): it makes a 1.1 GB file.
    private static bool AsksFor(int step) =>
        Environment.GetEnvironmentVariable("PL_CHECK_37_STEPS") is { Length: > 0 } list && list.Split(',').Contains(step.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private async Task FlowAsync()
    {
        var run = _run;
        run.Note(_isEmulator
            ? "the emulator runs steps 1, 4, 5 and 6, and step 9 when PL_CHECK_37_STEPS names it (timings are printed, not judged)"
            : "the phone runs steps 1 to 9 (the Debug app: timings are printed, not judged)");

        await LogInAsync();
        await OpenEnginePageAsync();
        if (Wants(1)) await Step1SqliteAsync();
        if (!_isEmulator)
        {
            if (Wants(2)) await Step2SpeedAsync();
            if (Wants(3)) await Step3GridWhileHashingAsync();
        }

        if (Wants(4))
        {
            await Step4BackUpAsync();
            await Step4ChoiceAsync();
        }

        if (Wants(5)) await Step5ServerStoppedAsync();
        if (Wants(6)) await Step6AppKilledAsync();
        if (!_isEmulator)
        {
            if (Wants(7)) await Step7LinkCutAsync();
            if (Wants(8)) await Step8PauseAsync();
        }

        if (_isEmulator ? AsksFor(9) : Wants(9))
        {
            await Step9LimitsAsync();
            await Step9ChoiceAsync();
        }

        run.Note("---- 10. clean end: see the closing checks below ----");
    }

    // =====================================================================================================================
    // login and step 1
    // =====================================================================================================================

    private async Task LogInAsync()
    {
        var d = _d;
        var run = _run;
        await d.StopAndClearAsync();
        await d.StartAppAsync();
        run.Check(await d.WaitAsync("connect-title"), "A first start shows Connect");
        await d.TypeAsync("[data-testid=server-address]", $"127.0.0.1:{_proxy!.Port}");
        await d.TapAsync("[data-testid=connect-button]");
        run.Check(await d.WaitAsync("server-name"), "Connect leads to Login");
        await d.LogInAsync();
        var inApp = await d.WaitAsync("tab-photos", 30);
        await d.CloseOtherWindowAsync("login");
        run.Check(inApp, "Login opens Photos");
    }

    private async Task Step1SqliteAsync()
    {
        var run = _run;
        run.Note("---- 1. SQLite and the page ----");
        await OpenEnginePageAsync();
        var view = await WaitViewAsync(v => v.SqliteOk || v.SqliteVersion.StartsWith("FAILED", StringComparison.Ordinal), TimeSpan.FromSeconds(30));
        var abi = (await _adb.RunAsync(["shell", "getprop", "ro.product.cpu.abi"], _token)).Trim();
        run.Check(view is { SqliteOk: true }, $"1. The native SQLite library loads on this phone ({abi}) and answers: version {view?.SqliteVersion}");
        run.Check(_d.ConsoleProblems.Count == 0, $"1. The engine page opened with no console error ({_d.ConsoleProblems.Count})");
        await _d.ShotAsync("1-engine-page");
    }

    // =====================================================================================================================
    // step 2: fingerprint speed
    // =====================================================================================================================

    private double _hashSeconds1Gb;

    private async Task Step2SpeedAsync()
    {
        var run = _run;
        run.Note("---- 2. fingerprint speed ----");
        await ResetAllAsync();

        if (!await HasRoomAsync(1024 + 1024, "the 1 GB video"))
        {
            return;
        }

        var made = await CommandAsync("make speed-1gb.mp4 1048576 video", TimeSpan.FromMinutes(10));
        run.Note($"2. {made.CommandText}");
        await MeasureHashAsync("speed-1gb.mp4", 1024);

        if (Environment.GetEnvironmentVariable("PL_CHECK_37_4GB") == "1")
        {
            await CommandAsync("delete speed-1gb.mp4");
            await CommandAsync("reset list");
            const int fourGbKb = 4_188_160; // 4,090 MB: just under the server's 4,096 MB limit
            if (await HasRoomAsync(4090 + 2048, "the 4 GB video"))
            {
                made = await CommandAsync($"make speed-4gb.mp4 {fourGbKb} video", TimeSpan.FromMinutes(20));
                run.Note($"2. {made.CommandText}");
                await MeasureHashAsync("speed-4gb.mp4", 4090);
                await CommandAsync("delete speed-4gb.mp4");
            }

            // The 1 GB file comes back for step 3.
            await CommandAsync("make speed-1gb.mp4 1048576 video", TimeSpan.FromMinutes(10));
        }
        else
        {
            run.Note("2. The 4 GB video is only made with PL_CHECK_37_4GB=1 (once, in the final gate)");
        }
    }

    private async Task<bool> HasRoomAsync(long neededMb, string what)
    {
        var free = await FreeMegabytesAsync();
        if (free is null || free < neededMb)
        {
            _run.Skip($"Not enough room on the phone for {what}: {free} MB free, {neededMb} MB needed (the file and a margin). Not made.");
            return false;
        }

        _run.Note($"the phone has {free} MB free (needs {neededMb} MB for {what})");
        return true;
    }

    private async Task MeasureHashAsync(string name, long megabytes)
    {
        var run = _run;
        var temperatureBefore = await BatteryTemperatureAsync();
        var cpuBefore = await CpuSecondsAsync();
        var memoryBefore = await _app.MemoryKbAsync(_token);
        var memory = new List<long>();
        var before = (await ReadAsync()).CommandCount;

        var watch = Stopwatch.StartNew();
        await TapEngineAsync("engine-hash");
        EngineView? done = null;
        while (done is null)
        {
            if (watch.Elapsed > TimeSpan.FromMinutes(30))
            {
                throw new VisualCheckException("The fingerprints took longer than 30 minutes.");
            }

            var view = await ReadAsync();
            if (view.CommandCount > before)
            {
                done = view;
                break;
            }

            if (await _app.MemoryKbAsync(_token) is { } kb)
            {
                memory.Add(kb);
            }

            await Task.Delay(1500, _token);
        }

        var cpuAfter = await CpuSecondsAsync();
        var temperatureAfter = await BatteryTemperatureAsync();
        run.Check(done.HashText.StartsWith("hashed 1 file(s)", StringComparison.Ordinal), $"2. {name}: the app made the fingerprint ({done.HashText})");
        if (name.Contains("1gb", StringComparison.Ordinal))
        {
            _hashSeconds1Gb = Math.Max(1, watch.Elapsed.TotalSeconds);
        }

        var gigabytes = megabytes / 1024.0;
        run.Note(string.Create(CultureInfo.InvariantCulture,
            $"2. {name} (printed, not judged): {done.HashText}; CPU {cpuAfter - cpuBefore:0.0} s = {(cpuAfter - cpuBefore) / gigabytes:0.0} s per GB; "
            + $"memory of the app {memoryBefore / 1024} MB before, {(memory.Count > 0 ? memory.Min() / 1024 : 0)} to {(memory.Count > 0 ? memory.Max() / 1024 : 0)} MB while hashing ({memory.Count} samples); "
            + $"battery {temperatureBefore:0.0} to {temperatureAfter:0.0} degrees"));
        if (memory.Count > 0 && memoryBefore is { } start)
        {
            // Not a judged time, but a fact of the design: the file is streamed, never held in memory.
            run.Check(memory.Max() < start + (256L * 1024), $"2. {name}: the app's memory stayed flat while the file was read (at most {(memory.Max() - start) / 1024} MB more than before; a file held in memory would add {megabytes} MB)");
        }

        // Is the fingerprint right? The phone's own tool reads the same file again.
        var item = done.Items.FirstOrDefault(i => i.Name == name);
        var phoneHash = (await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sha256sum {MediaPath}/{name}"], _token)).Split(' ')[0].Trim();
        run.Check(item is not null && item.Sha.Length == 64 && string.Equals(item.Sha, phoneHash, StringComparison.OrdinalIgnoreCase),
            $"2. {name}: the engine's fingerprint equals the phone's own sha256sum ({item?.Sha[..Math.Min(12, item.Sha.Length)]}...)");
    }

    // =====================================================================================================================
    // step 3: the grid scrolls while fingerprints are made
    // =====================================================================================================================

    private async Task Step3GridWhileHashingAsync()
    {
        var run = _run;
        run.Note("---- 3. scrolling while fingerprints are made ----");
        if (_hashSeconds1Gb <= 0)
        {
            run.Skip("3. Step 2 did not measure the speed (no room for the 1 GB video), so there is no long fingerprint job to scroll against");
            return;
        }

        await CommandAsync("reset list");
        await GoToPhotosAsync();
        var baseline = await FlingsAsync(8);
        run.Note($"3. grid flings with nothing else going on (printed, not judged): {baseline}");

        // Enough rounds to keep the fingerprint thread busy for about 45 seconds.
        var rounds = Math.Max(3, (int)Math.Ceiling(45 / _hashSeconds1Gb));
        await OpenEnginePageAsync();
        await _d.Page.FillAsync("[data-testid=engine-command]", $"hash {rounds}");
        await TapElementAsync("[data-testid=engine-do]");
        await WaitViewAsync(v => v.CommandBusy, TimeSpan.FromSeconds(20));

        await GoToPhotosAsync();
        var scrolled = await FlingsAsync(8);
        await OpenEnginePageAsync();
        var stillBusy = (await ReadAsync()).CommandBusy;
        run.Check(stillBusy, $"3. The fingerprints were still being made when the last fling ended ({rounds} rounds of 1 GB were started, about {rounds * _hashSeconds1Gb:0} s of work)");
        run.Note($"3. grid flings WHILE fingerprints are made (printed, not judged; the Debug app): {scrolled}");
        run.Check(scrolled.Frames > 0, "3. The page kept drawing frames while the fingerprints were made (the screen did not freeze)");
        var done = await WaitViewAsync(v => !v.CommandBusy && v.HashText.StartsWith("hashed", StringComparison.Ordinal), TimeSpan.FromMinutes(10));
        run.Check(done is not null, $"3. The fingerprint job ended well ({done?.HashText})");
        await CommandAsync("delete speed-1gb.mp4");
    }

    private async Task GoToPhotosAsync()
    {
        await _d.Page.EvaluateAsync("() => Blazor.navigateTo('/')");
        var months = await _d.WaitConditionAsync("document.querySelectorAll('[data-testid=month]').length > 0", TimeSpan.FromSeconds(30));
        _run.Check(months, "The Photos page shows the library's months");
        await _d.WaitConditionAsync(
            "(() => { const imgs = [...document.querySelectorAll('.timeline-grid img')]; return imgs.length >= 6 && imgs.slice(0, 6).every(i => i.complete && i.naturalWidth > 0); })()",
            TimeSpan.FromSeconds(30));
    }

    /// <summary>Real flings up and down (<c>adb input swipe</c>); the frame times are written by the page itself.</summary>
    private async Task<FrameStats> FlingsAsync(int count)
    {
        var size = await _d.Page.EvaluateAsync<double[]>("() => [innerWidth, innerHeight]");
        var x = size[0] / 2;
        await _d.Page.EvaluateAsync("() => { window.__fr = { t: [], on: true }; const loop = t => { if (!window.__fr.on) return; window.__fr.t.push(t); requestAnimationFrame(loop); }; requestAnimationFrame(loop); }");
        for (var i = 0; i < count; i++)
        {
            var up = i % 2 == 0;
            await _d.SwipeAsync(x, size[1] * (up ? 0.8 : 0.2), x, size[1] * (up ? 0.2 : 0.8), 120);
            await Task.Delay(1000, _token);
        }

        var times = await _d.Page.EvaluateAsync<double[]>("() => { window.__fr.on = false; return window.__fr.t; }");
        return FrameStats.From(times);
    }

    // =====================================================================================================================
    // step 4: back up, then a second run
    // =====================================================================================================================

    private async Task Step4BackUpAsync()
    {
        var run = _run;
        run.Note("---- 4. about 10 photos and 2 videos: backup, then a second run ----");
        await OpenEnginePageAsync();
        await ResetAllAsync();
        var photos = MakePictures("IMG_", 10, 100);
        await PushToMediaAsync(photos);
        var videoKb = _isEmulator ? 4096 : 20480;
        await CommandAsync($"make clip-1.mp4 {videoKb} video");
        await CommandAsync($"make clip-2.mp4 {videoKb} video");

        var (http, api) = await PcApiAsync();
        using (http)
        {
            var before = await CountLibraryAsync(api);
            var mark = AllRequests().Count;
            var watch = Stopwatch.StartNew();
            await TapEngineAsync("engine-run");
            var done = await WaitRunEndedAsync(TimeSpan.FromMinutes(10));
            run.Check(done is { Kind: "Complete" }, $"4. First run: \"Backup complete\" ({done?.Kind}: {done?.Message}) in {watch.Elapsed.TotalSeconds:0} s");
            if (done is null)
            {
                return;
            }

            run.Check(done.BackedUp == 12 && done.Uploaded == 12, $"4. 12 items are backed up and 12 were sent ({done.BackedUp} backed up, {done.Uploaded} sent, {done.BytesSent} bytes)");
            await _d.ShotAsync("4-first-run");

            var hashes = done.Items.Where(i => !i.Gone).Select(i => i.Sha).ToList();
            var check = await api.CheckAssetsAsync(hashes, _token);
            run.Check(hashes.Count == 12 && check.Missing.Count == 0 && check.DeletedOnServer.Count == 0, $"4. The server has all 12 fingerprints (asked from this computer: {check.Missing.Count} missing, {hashes.Count} asked)");
            var after = await CountLibraryAsync(api);
            run.Check(after == before + 12, $"4. The server's library grew by 12 items ({before} to {after})");
            var requests = (await SettledRequestsAsync()).Skip(mark).ToList();
            run.Note($"4. first run, requests the server saw: {BackupCheckRules.Count(requests, "POST", "/api/v1/uploads")} upload starts, {BackupCheckRules.Count(requests, "PATCH", "/api/v1/uploads")} PATCH, {BackupCheckRules.Count(requests, "POST", "/api/v1/assets/check")} checks");

            // The second run: nothing is read, nothing is sent, one check for 12 items.
            await CommandAsync("counters");
            mark = AllRequests().Count;
            await TapEngineAsync("engine-run");
            var second = await WaitRunEndedAsync(TimeSpan.FromMinutes(5));
            run.Check(second is { Kind: "Complete" }, $"4. Second run: \"Backup complete\" ({second?.Kind})");
            if (second is null)
            {
                return;
            }

            run.Check(second.Uploaded == 0 && second.BytesSent == 0, $"4. The second run uploads 0 ({second.Uploaded} sent, {second.BytesSent} bytes)");
            run.Check(second.FilesOpened == 0 && second.BytesRead == 0, $"4. The second run reads no file at all ({second.FilesOpened} files opened, {second.BytesRead} bytes read)");
            requests = (await SettledRequestsAsync()).Skip(mark).ToList();
            var checks = BackupCheckRules.Count(requests, "POST", "/api/v1/assets/check");
            run.Check(checks == 1, $"4. The second run asked the server with ONE check for the 12 items ({checks} check request(s))");
            run.Check(BackupCheckRules.Count(requests, "POST", "/api/v1/uploads") == 0 && BackupCheckRules.Count(requests, "PATCH", "/api/v1/uploads") == 0, "4. The server saw no upload start and no PATCH in the second run");
            await _d.ShotAsync("4-second-run");
        }
    }

    // =====================================================================================================================
    // steps 5 to 8: something goes wrong in the middle of an upload
    // =====================================================================================================================

    /// <summary>One big video alone on the phone; the list and the counters are empty. Returns its size in bytes.</summary>
    private async Task<long> PrepareBigUploadAsync(string name)
    {
        await ResetAllAsync();
        var kb = UploadMegabytes * 1024;
        var made = await CommandAsync($"make {name} {kb} video", TimeSpan.FromMinutes(10));
        _run.Note($"{made.CommandText}");
        return kb * 1024;
    }

    /// <summary>Starts a run and waits until about a third of the file is sent. Returns the view at that moment.</summary>
    private async Task<EngineView?> RunUntilPartlySentAsync(long size)
    {
        await TapEngineAsync("engine-run");
        return await WaitViewAsync(v => v.Stage == "Uploading" && v.BytesTotal == size && v.BytesDone >= size * 3 / 10, TimeSpan.FromMinutes(10));
    }

    private async Task Step5ServerStoppedAsync()
    {
        var run = _run;
        run.Note($"---- 5. the server is stopped in the middle of an upload ({UploadMegabytes} MB) ----");
        var size = await PrepareBigUploadAsync("up-stop.mp4");
        var mark = AllRequests().Count;
        var partly = await RunUntilPartlySentAsync(size);
        run.Check(partly is not null, $"5. The upload is under way ({partly?.BytesDone / Mb} of {UploadMegabytes} MB sent)");
        if (partly is null)
        {
            return;
        }

        var stoppedAt = partly.BytesDone;
        await RestartServerAsync(_serverArguments, startAgain: false);
        run.Note($"5. the server process was killed at about {stoppedAt / Mb} MB");
        var waiting = await WaitViewAsync(v => v.Stage == "WaitingForServer" || !v.Running, TimeSpan.FromMinutes(3));
        run.Check(waiting is { Running: true, Stage: "WaitingForServer" }, $"5. The engine waits for the server (stage {waiting?.Stage}, running {waiting?.Running})");
        await _d.ShotAsync("5-waiting");
        await Task.Delay(3000, _token);
        await StartServerAgainAsync();
        run.Note("5. the server is started again on the same library");

        var done = await WaitRunEndedAsync(TimeSpan.FromMinutes(15));
        await JudgeResumedUploadAsync("5", done, "up-stop.mp4", size, stoppedAt, mark, "WaitingForServer");
    }

    private async Task Step6AppKilledAsync()
    {
        var run = _run;
        run.Note($"---- 6. the app is killed in the middle of an upload ({UploadMegabytes} MB) ----");
        var size = await PrepareBigUploadAsync("up-kill.mp4");
        var mark = AllRequests().Count;
        var partly = await RunUntilPartlySentAsync(size);
        run.Check(partly is not null, $"6. The upload is under way ({partly?.BytesDone / Mb} of {UploadMegabytes} MB sent)");
        if (partly is null)
        {
            return;
        }

        var killedAt = partly.BytesDone;
        await _d.CloseViewAsync();
        await _app.StopAsync(_token); // am force-stop: the process dies at once, nothing is saved on the way out
        run.Note($"6. the app was killed (force-stop) at about {killedAt / Mb} MB");
        await Task.Delay(2000, _token);
        await _d.StartAppAsync();
        run.Check(await _d.WaitAsync("tab-photos", 30), "6. The app starts logged in (Photos) after the kill: the login survived");
        await OpenEnginePageAsync();
        var afterStart = await WaitViewAsync(v => v.Items.Count > 0, TimeSpan.FromSeconds(30));
        var item = afterStart?.Item("up-kill.mp4");
        run.Check(item is { State: "Uploading" }, $"6. After the restart the list still knows the half upload (state {item?.State}, saved offset {item?.Offset / Mb} MB)");
        await _d.ShotAsync("6-after-kill");

        await TapEngineAsync("engine-run");
        var done = await WaitRunEndedAsync(TimeSpan.FromMinutes(15));
        await JudgeResumedUploadAsync("6", done, "up-kill.mp4", size, killedAt, mark, breakStage: null);
    }

    private async Task Step7LinkCutAsync()
    {
        var run = _run;
        run.Note($"---- 7. the link is cut in the middle of an upload ({UploadMegabytes} MB) ----");
        var size = await PrepareBigUploadAsync("up-cut.mp4");
        var mark = AllRequests().Count;
        var partly = await RunUntilPartlySentAsync(size);
        run.Check(partly is not null, $"7. The upload is under way ({partly?.BytesDone / Mb} of {UploadMegabytes} MB sent)");
        if (partly is null)
        {
            return;
        }

        var cutAt = partly.BytesDone;
        _proxy!.Cut();
        await _d.UnlinkAsync(_proxy.Port);
        run.Note($"7. the link was cut at about {cutAt / Mb} MB: every open connection reset, adb reverse removed");
        var waiting = await WaitViewAsync(v => v.Stage == "WaitingForServer" || !v.Running, TimeSpan.FromMinutes(3));
        run.Check(waiting is { Running: true, Stage: "WaitingForServer" }, $"7. The engine waits for the server (stage {waiting?.Stage})");
        await Task.Delay(5000, _token);
        await _d.LinkAsync(_proxy.Port, _proxy.Port);
        _proxy.Restore();
        run.Note("7. the link is back (adb reverse again, the go-between listens again)");

        var done = await WaitRunEndedAsync(TimeSpan.FromMinutes(15));
        await JudgeResumedUploadAsync("7", done, "up-cut.mp4", size, cutAt, mark, "WaitingForServer");
    }

    private async Task Step8PauseAsync()
    {
        var run = _run;
        run.Note($"---- 8. pause and resume in the middle of an upload ({UploadMegabytes} MB) ----");
        var size = await PrepareBigUploadAsync("up-pause.mp4");
        var mark = AllRequests().Count;
        var partly = await RunUntilPartlySentAsync(size);
        run.Check(partly is not null, $"8. The upload is under way ({partly?.BytesDone / Mb} of {UploadMegabytes} MB sent)");
        if (partly is null)
        {
            return;
        }

        await TapEngineAsync("engine-pause");
        var paused = await WaitViewAsync(v => v.Paused && v.Stage == "Paused", TimeSpan.FromSeconds(60));
        run.Check(paused is not null, $"8. The page says the backup is paused (stage {paused?.Stage})");
        await _d.ShotAsync("8-paused");
        await Task.Delay(3000, _token); // a piece on its way ends
        var bytesBefore = _proxy!.BytesToServer;
        var requestsBefore = (await SettledRequestsAsync()).Count;
        await Task.Delay(12_000, _token);
        var sent = _proxy.BytesToServer - bytesBefore;
        var during = (await SettledRequestsAsync()).Skip(requestsBefore).ToList();
        // The app has its own "Is the server on?" watch (a server/info request every 30 s, task 3.4); it is not the engine. Anything else is.
        var newRequests = during.Count(r => !r.Path.StartsWith("/api/v1/server/info", StringComparison.Ordinal));
        if (during.Count > 0)
        {
            run.Note($"8. requests in the server log during the pause: {string.Join(", ", during.Select(r => $"{r.Method} {r.Path} {r.Status}"))}");
        }
        run.Check(sent < 64 * 1024 && newRequests == 0, $"8. While paused (12 s) nothing is sent to the server by the backup ({sent} bytes through the link, {newRequests} engine requests in its log)");
        var item = (await ReadAsync()).Item("up-pause.mp4");
        run.Check(item is { Tries: 0 }, $"8. The pause counted no try ({item?.Tries})");

        var pausedAt = partly.BytesDone;
        await TapEngineAsync("engine-resume");
        var done = await WaitRunEndedAsync(TimeSpan.FromMinutes(15));
        await JudgeResumedUploadAsync("8", done, "up-pause.mp4", size, pausedAt, mark, "Paused");
        run.Check(done?.Item("up-pause.mp4") is { Tries: 0 }, $"8. After the resume the item still has 0 tries ({done?.Item("up-pause.mp4")?.Tries})");
    }

    /// <summary>
    /// What steps 5 to 8 prove after the run ended: it is complete, the engine went on from an offset above 0 (not from the start), it sent
    /// about one file's worth of bytes in total (not the file twice), the server saw ONE upload start, and the server has the file.
    /// </summary>
    private async Task JudgeResumedUploadAsync(string step, EngineView? done, string name, long size, long interruptedAt, int requestMark, string? breakStage)
    {
        var run = _run;
        run.Check(done is { Kind: "Complete" }, $"{step}. The run ends with \"Backup complete\" ({done?.Kind}: {done?.Message})");
        if (done is null)
        {
            return;
        }

        var log = BackupCheckRules.PageLog(done.LogLines);
        var lastBreak = breakStage is null ? 0 : done.LogLines.Select((l, i) => (l, i)).Where(p => p.l.Contains($" {breakStage} ", StringComparison.Ordinal)).Select(p => p.i).DefaultIfEmpty(0).Max();
        run.Note($"{step}. the engine page log from the last {breakStage ?? "start"} line on: " + string.Join(" | ", done.LogLines.Skip(Math.Max(0, lastBreak - 1)).Take(7).Select(l => l.Length > 100 ? l[..100] : l)));
        var resumed = breakStage is null ? BackupCheckRules.FirstUploading(log) : BackupCheckRules.FirstUploadingAfter(log, breakStage);
        run.Check(resumed is not null && resumed.BytesDone >= interruptedAt - (8 * Mb) && resumed.BytesDone <= interruptedAt + (64 * Mb),
            $"{step}. It went on from an offset above 0, not from the start: the FIRST Uploading line after the interruption is at {resumed?.BytesDone / Mb} MB (interrupted at about {interruptedAt / Mb} MB, file {size / Mb} MB)");
        run.Check(done.BytesSent <= size + (24 * Mb), $"{step}. The file was not sent twice: {done.BytesSent / Mb} MB sent in the run that ended it, for a {size / Mb} MB file");
        run.Check(done.Item(name) is { State: "Confirmed" }, $"{step}. The item is Confirmed ({done.Item(name)?.State})");

        var requests = (await SettledRequestsAsync()).Skip(requestMark).ToList();
        var starts = BackupCheckRules.Count(requests, "POST", "/api/v1/uploads");
        run.Check(starts == 1, $"{step}. The server's log shows ONE upload start for the file ({starts}); no second POST");

        // After a restart the new server's own log has the HEAD and the PATCH; after an app kill or a cut link they are in the same log.
        var heads = BackupCheckRules.Count(requests, "HEAD", "/api/v1/uploads/");
        var patches = BackupCheckRules.Count(requests, "PATCH", "/api/v1/uploads/");
        run.Check(heads >= 1 && patches >= 1, $"{step}. The server's log shows HEAD and PATCH requests ({heads} HEAD, {patches} PATCH)");

        var (http, api) = await PcApiAsync();
        using (http)
        {
            var check = await api.CheckAssetsAsync([done.Item(name)?.Sha ?? "0"], _token);
            run.Check(check.Missing.Count == 0, $"{step}. The server has the file (asked from this computer by its fingerprint)");
        }
    }

    // =====================================================================================================================
    // step 9: the limits
    // =====================================================================================================================

    private async Task Step9LimitsAsync()
    {
        var run = _run;
        run.Note("---- 9. limits: too big, a type the server does not take, deleted forever, still being written, server full ----");

        // ---- 9a: one server with a low file limit ----
        await RestartServerAsync(["--MaxUploadSizeMb", "20"]);
        await ResetAllAsync();
        var pictures = MakePictures("LIM_", 4, 200);
        await PushToMediaAsync(pictures);
        var goneSha = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(pictures[3], _token)));
        await CommandAsync("make toobig.mp4 25600 video");
        await CommandAsync("make notes.pdf 100 junk");
        await CommandAsync("pending LIM_03.jpg on");

        // LIM_04.jpg is deleted forever on the server before the phone ever sees it as "missing".
        var (http, api) = await PcApiAsync();
        using (http)
        {
            await TusUpload.UploadAsync(http, pictures[3], new DateTime(2024, 6, 1, 12, 0, 0, DateTimeKind.Utc), _token);
            var asset = await FindAssetAsync(api, "LIM_04.jpg");
            await api.MoveToTrashAsync(asset.Id, _token);
            using (var purge = await http.DeleteAsync($"api/v1/trash/{asset.Id:D}", _token))
            {
                run.Check(purge.IsSuccessStatusCode, $"9. LIM_04.jpg was uploaded and deleted forever on the server ({(int)purge.StatusCode})");
            }

            var listed = false;
            for (var i = 0; i < 20 && !listed; i++)
            {
                listed = (await api.CheckAssetsAsync([goneSha], _token)).DeletedOnServer.Contains(goneSha);
                if (!listed)
                {
                    await Task.Delay(500, _token);
                }
            }

            run.Check(listed, "9. The server lists LIM_04.jpg as \"deleted forever\" (assets/check)");
        }

        var mark = AllRequests().Count;
        await TapEngineAsync("engine-run");
        var done = await WaitRunEndedAsync(TimeSpan.FromMinutes(5));
        run.Check(done is { Kind: "Complete" }, $"9a. \"Backup complete\" although some items are not sent ({done?.Kind}: {done?.Message})");
        if (done is null)
        {
            return;
        }

        run.Check(done.BackedUp == 2, $"9a. Two photos are backed up ({done.BackedUp})");
        run.Check(done.TooBig == 1 && done.Item("toobig.mp4") is { State: "TooBig" }, $"9a. The 25 MB video is TooBig for the 20 MB limit ({done.TooBig}; {done.Item("toobig.mp4")?.State})");
        run.Check(done.NotAcceptedType == 1 && done.Item("notes.pdf") is { State: "NotAccepted", Reason: "Type" }, $"9a. The .pdf file is NotAccepted (type) ({done.NotAcceptedType}; {done.Item("notes.pdf")?.State} {done.Item("notes.pdf")?.Reason})");
        run.Check(done.DeletedOnServer == 1 && done.Item("LIM_04.jpg") is { State: "DeletedOnServer" }, $"9a. The photo deleted forever on the server is DeletedOnServer ({done.DeletedOnServer}; {done.Item("LIM_04.jpg")?.State})");
        run.Check(done.Skipped == 1 && done.Item("LIM_03.jpg") is null, $"9a. The file still being written is skipped, no row ({done.Skipped} skipped)");
        run.Check(done.Waiting == 0, $"9a. Nothing is left waiting ({done.Waiting})");
        var read = done.ItemsRead;
        run.Check(!read.Contains("toobig.mp4") && !read.Contains("notes.pdf") && !read.Contains("LIM_03.jpg"),
            $"9a. The too big file, the .pdf and the file being written were never read ({string.Join(", ", read)} were read)");
        var requests = (await SettledRequestsAsync()).Skip(mark).ToList();
        var starts = BackupCheckRules.Count(requests, "POST", "/api/v1/uploads");
        run.Check(starts == 2, $"9a. The server saw exactly 2 upload starts, one per photo that is sent ({starts})");
        await _d.ShotAsync("9a-limits");

        // The file is finished being written: the next run takes it.
        await CommandAsync("pending LIM_03.jpg off");
        await TapEngineAsync("engine-run");
        var next = await WaitRunEndedAsync(TimeSpan.FromMinutes(5));
        run.Check(next is { Kind: "Complete", BackedUp: 3, Skipped: 0 }, $"9a. When the file is finished the next run backs it up ({next?.BackedUp} backed up, {next?.Skipped} skipped)");

        // ---- 9b: a server that is full ----
        run.Note("---- 9b. a server with room for 1 GB ----");
        await EmptyServerLibraryAsync();
        await RestartServerAsync(["--MaxStorageGb", "1"]);
        await ResetAllAsync();
        if (!await HasRoomAsync(1100 + 1024 + 256, "the 1.1 GB video"))
        {
            return;
        }

        await CommandAsync("make full-1.mp4 61440 video");
        await CommandAsync("make full-2.mp4 61440 video");
        await CommandAsync("make full-big.mp4 1126400 video", TimeSpan.FromMinutes(10));
        await TapEngineAsync("engine-run");
        var full = await WaitRunEndedAsync(TimeSpan.FromMinutes(10));
        run.Check(full is { Kind: "ServerFull" }, $"9b. The run ends as ServerFull ({full?.Kind})");
        if (full is null)
        {
            return;
        }

        run.Note($"9b. the words the app shows: \"{full.Message}\" (server's reason: \"{full.ResultReason}\")");
        run.Check(full.Message.Length > 0, "9b. There is a plain sentence for the screen");
        run.Check(full.BackedUp == 2 && full.Waiting == 1, $"9b. The two smaller files were sent first, the big one waits ({full.BackedUp} backed up, {full.Waiting} waiting)");
        run.Check(full.Item("full-big.mp4") is { Tries: 0, State: not ("NotAccepted" or "TooBig") }, $"9b. The big file is not marked \"not accepted\" and has no try ({full.Item("full-big.mp4")?.State}, tries {full.Item("full-big.mp4")?.Tries})");
        await _d.ShotAsync("9b-server-full");
    }

    // =====================================================================================================================
    // helpers
    // =====================================================================================================================

    /// <summary>The phone's test folder and list are emptied (the page's own commands).</summary>
    private async Task ResetAllAsync()
    {
        await CommandAsync("reset media");
        await CommandAsync("reset list");
        await CommandAsync("counters");
    }

    private async Task<int> CountLibraryAsync(DevApi api)
    {
        var total = 0;
        foreach (var month in await api.GetMonthsAsync(_token))
        {
            total += (await api.GetMonthAsync(month, _token)).Count;
        }

        return total;
    }

    private async Task<PhotoLibrary.Contracts.Assets.AssetSummary> FindAssetAsync(DevApi api, string fileName)
    {
        foreach (var month in await api.GetMonthsAsync(_token))
        {
            var found = (await api.GetMonthAsync(month, _token)).FirstOrDefault(a => a.OriginalFileName == fileName);
            if (found is not null)
            {
                return found;
            }
        }

        throw new VisualCheckException($"The server has no item named {fileName}.");
    }

    /// <summary>Everything in the library goes to the trash and the trash is emptied (so the server's used space is 0 again).</summary>
    private async Task EmptyServerLibraryAsync()
    {
        var (http, api) = await PcApiAsync();
        using (http)
        {
            foreach (var month in await api.GetMonthsAsync(_token))
            {
                foreach (var item in await api.GetMonthAsync(month, _token))
                {
                    await api.MoveToTrashAsync(item.Id, _token);
                }
            }

            using var empty = await http.PostAsync("api/v1/trash/empty", content: null, _token);
            var gone = false;
            for (var i = 0; i < 90 && !gone; i++)
            {
                gone = (await api.GetTrashAsync(_token)).TotalCount == 0;
                if (!gone)
                {
                    await Task.Delay(1000, _token);
                }
            }

            _run.Check(empty.IsSuccessStatusCode && gone, "9b. The server's library and trash are empty again (its used space is 0)");
        }
    }
}
