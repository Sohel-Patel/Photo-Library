using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>The steps of parts B and C (see <c>PhoneBackupServiceCheck.cs</c>).</summary>
public sealed partial class PhoneBackupAccessCheck
{
    private async Task<bool> StartBackupAsync(string label)
    {
        var answer = await BackupCommandAsync("start");
        _run.Check(answer == "started", $"{label}: \"Backup now\" starts the backup ({answer})");
        return answer == "started";
    }

    private async Task<BackupStatusView?> WaitUploadingAsync(long minimumSent, int seconds = 120) =>
        await WaitStatusAsync(s => s.Stage == "Uploading" && s.Sent >= minimumSent, TimeSpan.FromSeconds(seconds));

    /// <summary>Waits until the backup is idle again; says how the run ended.</summary>
    private async Task<BackupStatusView?> WaitEndedAsync(string label, string expectedKind, int seconds = 300)
    {
        var ended = await WaitStatusAsync(s => s.IsIdle, TimeSpan.FromSeconds(seconds));
        _run.Check(ended is not null && ended.LastKind == expectedKind, $"{label}: the run ends as {expectedKind} ({ended?.Last ?? "never ended"})");
        return ended;
    }

    private async Task SaveScreenAsync(string name)
    {
        try
        {
            await _run.SaveFileAsync($"{name}.png", await _adb.ScreenshotAsync(_token), _token);
        }
        catch (Exception ex) when (ex is VisualCheckException or IOException)
        {
            _run.Note($"(no picture of {name}: {ex.Message.Split('\n')[0]})");
        }
    }

    /// <summary>Reads every "flags=" of the dump: Android 13 prints numbers (0x62), Android 16 prints names (ONGOING_EVENT|FOREGROUND_SERVICE).</summary>
    private static (bool Ongoing, bool Foreground) NotificationFlags(string notification)
    {
        var ongoing = false;
        var foreground = false;
        var rest = notification;
        while (rest.IndexOf("flags=", StringComparison.Ordinal) is var at and >= 0)
        {
            rest = rest[(at + 6)..];
            var token = new string(rest.TakeWhile(c => !char.IsWhiteSpace(c) && c != ',' && c != ')').ToArray());
            if (token.StartsWith("0x", StringComparison.Ordinal) && int.TryParse(token[2..], System.Globalization.NumberStyles.HexNumber, null, out var number))
            {
                ongoing |= (number & 0x2) != 0;
                foreground |= (number & 0x40) != 0;
            }
            else
            {
                ongoing |= token.Contains("ONGOING_EVENT", StringComparison.Ordinal);
                foreground |= token.Contains("FOREGROUND_SERVICE", StringComparison.Ordinal);
            }
        }

        return (ongoing, foreground);
    }

    // =====================================================================================================================
    // Part B
    // =====================================================================================================================

    private async Task StepB1RunAndCompleteAsync()
    {
        var run = _run;
        run.Note("---- B1. A backup runs in the foreground service and ends as Complete ----");
        var small = new[]
        {
            Describe(MakePictureWithPlace("PL38b-small-1.jpg", 411), hasPlace: true, isVideo: false),
            Describe(MakePictureWithPlace("PL38b-small-2.jpg", 412), hasPlace: true, isVideo: false),
            Describe(MakePictureWithoutPlace("PL38b-small-3.jpg", 413), hasPlace: false, isVideo: false),
        };
        var big = MakeBigPicture("PL38b-big-1.jpg", 421, BigMegabytes);
        foreach (var file in small.Append(big))
        {
            await PushAsync(file);
        }

        _proxy!.MaxBytesPerSecondToServer = 3 * Megabyte;
        if (!await StartBackupAsync("B1"))
        {
            return;
        }

        var uploading = await WaitUploadingAsync(4 * Megabyte);
        run.Check(uploading is not null, $"B1. The backup is uploading ({uploading?.File}, {uploading?.Sent / Megabyte} MB sent)");

        // What the SYSTEM says while it runs (this is also the positive control of the lock reader: a lock IS seen).
        run.Check(await ServiceRunningAsync(), "B1. The foreground service is running (dumpsys activity services)");
        var services = await _adb.RunAsync(["shell", "dumpsys", "activity", "services", PhoneApp.PackageId], _token);
        run.Check(services.Contains("isForeground=true", StringComparison.Ordinal), "B1. Android counts it as a FOREGROUND service");
        var type = await ServiceTypeFromManifestAsync();
        run.Check(type == 1, $"B1. The service's type in the installed app's manifest is dataSync (foregroundServiceType = {type?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not read"}; Android 13 prints no type in its dump)");

        var locks = await SystemLocksAsync();
        run.Check(locks.Wake, "B1. While the backup runs, the wake lock IS held (the lock reader sees it)");
        run.Check(locks.Wifi, "B1. While the backup runs, the Wi-Fi lock IS held (the lock reader sees it)");

        var notification = await NotificationAsync();
        run.Check(notification is not null, "B1. The backup notification is posted (id 3801)");
        if (notification is not null)
        {
            var flags = NotificationFlags(notification);
            run.Check(notification.Contains("channel=backup", StringComparison.Ordinal), "B1. It is in the channel \"backup\"");
            run.Check(notification.Contains("importance=2", StringComparison.Ordinal), "B1. The channel is quiet (low importance)");
            run.Check(flags.Ongoing && flags.Foreground, $"B1. It is ongoing and belongs to the foreground service (ongoing {flags.Ongoing}, foreground service {flags.Foreground})");
            run.Check(notification.Contains("\"Stop\"", StringComparison.Ordinal), "B1. It has a Stop button");
            run.Check(notification.Contains("Backing up photos", StringComparison.Ordinal), "B1. Its title says \"Backing up photos\"");
            var publicAt = notification.IndexOf("publicVersion=", StringComparison.Ordinal);
            run.Check(publicAt >= 0, "B1. It has a public version for the lock screen");
            if (publicAt >= 0)
            {
                var publicPart = notification[publicAt..];
                run.Note($"B1. the public version as Android shows it: {publicPart.Split('\n')[0].Trim()}");
                run.Check(publicPart.Split('\n')[0].Contains("vis=PUBLIC", StringComparison.Ordinal), "B1. The public version is marked public");
            }

            await SaveScreenAsync("B1-notification-text");
            await _run.SaveFileAsync("B1-notification.txt", System.Text.Encoding.UTF8.GetBytes(notification), _token);
        }

        var ended = await WaitEndedAsync("B1", "Complete");
        var final = await NotificationAsync(EndedNotificationId);
        run.Check(final is not null && final.Contains("Backup complete", StringComparison.Ordinal), "B1. The answer (id 3802) says \"Backup complete\"");
        run.Check(await NotificationAsync() is null, "B1. The progress notification (id 3801, with its Stop button) is gone");
        run.Check(final is not null && !NotificationFlags(final).Ongoing, "B1. The finished notification is no longer ongoing (it can be swiped away)");
        CheckServerHas("B1", [.. small, big]);
        await AssertNothingHeldAsync("B1 (Complete)");
        _ = ended;
        await DropAsync(big);
    }

    private async Task StepB2SecondRunAsync()
    {
        var run = _run;
        run.Note("---- B2. A second run sends nothing ----");
        var countBefore = ServerFingerprints().Count;
        var bytesBefore = _proxy!.BytesToServer;
        if (!await StartBackupAsync("B2"))
        {
            return;
        }

        await WaitEndedAsync("B2", "Complete", 120);
        var sent = _proxy.BytesToServer - bytesBefore;
        run.Check(sent < 300_000, $"B2. Only small questions went to the server ({sent:N0} bytes, no photo)");
        run.Check(ServerFingerprints().Count == countBefore, "B2. The server's library did not change");
        await AssertNothingHeldAsync("B2 (second run)");
    }

    /// <summary>The upload speed through the check's link while B3 hunts for the Stop button (100 KB/s: 48 MB still to send take 8 minutes).</summary>
    public const int StopSearchBytesPerSecond = 100_000;

    // Gate 3.9c (owner's decision): before B3 the old notifications leave the shade, so the new backup notification and its Stop button are near
    // the top. The app's own old ones on every device (the Debug command; never while a backup runs). The "Download complete" notices of Android's
    // download app (left by check 3.3) only on an EMULATOR, and only hidden for an hour ("snooze"; nothing is deleted): on a real phone they are the
    // owner's own downloads, and the shade of a real phone is searched the same way as before.
    private async Task ClearOldNotificationsAsync()
    {
        var run = _run;
        var answer = await BackupCommandAsync("clear-notifications");
        run.Note($"B3. the app's old notifications: {answer}");
        if (!_isEmulator)
        {
            return;
        }

        var keys = BackupServiceProbe.NotificationKeys(await _adb.RunAsync(["shell", "dumpsys", "notification", "--noredact"], _token), BackupServiceProbe.DownloadsPackage);
        foreach (var chunk in keys.Chunk(20))
        {
            await _adb.RunAsync(["shell", string.Join("; ", chunk.Select(key => BackupServiceProbe.SnoozeCommand(key, NoticeSnoozeMilliseconds)))], _token);
        }

        var left = BackupServiceProbe.NotificationKeys(await _adb.RunAsync(["shell", "dumpsys", "notification", "--noredact"], _token), BackupServiceProbe.DownloadsPackage);
        run.Note($"B3. the emulator's old download notices: {keys.Count} hidden for an hour, {left.Count} left in the shade");
    }

    /// <summary>How long the old download notices stay out of the shade on the emulator (they come back by themselves).</summary>
    public const int NoticeSnoozeMilliseconds = 3_600_000;

    private async Task StepB3StopFromTheNotificationAsync()
    {
        var run = _run;
        run.Note("---- B3. Stop in the notification (a real finger) ----");
        var big = MakeBigPicture("PL38b-big-2.jpg", 431, BigMegabytes);
        await PushAsync(big);
        await ClearOldNotificationsAsync();
        _proxy!.MaxBytesPerSecondToServer = Megabyte;
        if (!await StartBackupAsync("B3"))
        {
            return;
        }

        var uploading = await WaitUploadingAsync(WholePieceMegabytes * Megabyte); // a Stop inside the first 8 MB piece may lose that piece: wait until one whole piece is surely on the server
        run.Check(uploading is not null, $"B3. The backup is uploading ({uploading?.Sent / Megabyte} MB sent)");

        // Hunting for the button in a long shade takes minutes: slow the upload so it cannot finish meanwhile. On EVERY device (gate 3.9c: on
        // the emulator it stayed at 1 MB/s, the 64 MB file was sent before the check reached the button, and B3 failed with "Backup complete").
        _proxy.MaxBytesPerSecondToServer = StopSearchBytesPerSecond;

        var tapped = await TapNotificationButtonAsync("Stop");
        if (tapped)
        {
            run.Check(true, "B3. The Stop button was found in the notification shade and tapped with a real finger");
        }
        else if (_isEmulator)
        {
            run.Check(false, "B3. The Stop button was found in the notification shade and tapped with a real finger");
        }
        else
        {
            // A real phone's shade holds the owner's own notifications, and ColorOS did not show ours where the check can reach it (the
            // system itself lists it, B1 proved that). Not a pass, not a fail: it is said plainly, the button is on the owner's hand-test list,
            // and the same Stop (the controller's) is sent by the Debug command so the rest of B3 still runs.
            run.Skip("B3. NOT VERIFIED on this phone: the Stop button could not be reached in its notification shade (the real tap is verified on the emulator; hand test for the owner). The Debug command \"stop\" is used instead for the rest of this step");
            await BackupCommandAsync("stop");
        }

        var ended = await WaitEndedAsync("B3", "Stopped", 60);
        run.Check(ended?.LastMessage.Contains("goes on from here", StringComparison.Ordinal) == true, $"B3. The words say it goes on from where it stopped ({ended?.LastMessage})");
        var notification = await NotificationAsync(EndedNotificationId);
        run.Check(notification is not null && notification.Contains("Backup ended", StringComparison.Ordinal), "B3. The answer (id 3802) says \"Backup ended\"");
        run.Check(await NotificationAsync() is null, "B3. The progress notification (id 3801, with its Stop button) is gone");
        await AssertNothingHeldAsync("B3 (Stop in the notification)");

        // Resume: from the saved place, not from byte 0.
        _proxy.MaxBytesPerSecondToServer = 3 * Megabyte;
        if (!await StartBackupAsync("B3 resume"))
        {
            return;
        }

        for (var sample = 0; sample < 12; sample++)
        {
            var s = await StatusAsync();
            run.Note($"B3 resume sample {sample}: stage {s.Stage}, done {s.Done / 1024.0 / 1024:0.0} MB, sent {s.Sent / 1024.0 / 1024:0.0} MB, total {s.Total / 1024.0 / 1024:0.0} MB");
            await Task.Delay(400, _token);
        }

        var resumed = await WaitStatusAsync(s => s.Stage == "Uploading" && s.Total > 0, TimeSpan.FromSeconds(90));
        run.Check(resumed is not null && resumed.Done >= 2 * Megabyte, $"B3. The next run goes on from the saved place, not from the start ({resumed?.Done / 1024.0 / 1024:0.0} MB of {resumed?.Total / 1024.0 / 1024:0.0} MB already there)");
        await WaitEndedAsync("B3 resume", "Complete");
        CheckServerHas("B3", big);
        await AssertNothingHeldAsync("B3 (resumed run)");
        await DropAsync(big);
    }
    /// <summary>
    /// Pulls the notification shade down, finds the button by its text and taps it. Closes the shade. Do Not Disturb (total silence, which the
    /// check switches on so no stranger's pop-up takes a tap) hides our notification from the shade on this phone, so it is off for this moment only.
    /// </summary>
    private async Task<bool> TapNotificationButtonAsync(string text)
    {
        var oldDnd = await _app.DoNotDisturbModeAsync(_token);
        await _app.RestoreDoNotDisturbAsync("0", _token);
        try
        {
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                await _adb.RunAsync(["shell", "cmd", "statusbar", "expand-notifications"], _token);
                await Task.Delay(1800, _token);
                var dump = await DumpAsync();
                if (!dump.Contains("com.android.systemui", StringComparison.Ordinal))
                {
                    // Found in task 3.8e: once the phone ignored the "expand" command and the app stayed in front (gesture navigation).
                    // Pull the shade down with a real finger instead, from the top edge.
                    var (w, h) = await _app.DisplaySizeAsync(_token);
                    await _adb.RunAsync(["shell", "input", "swipe", $"{w / 2}", "2", $"{w / 2}", $"{(int)(h * 0.6)}", "350"], _token);
                    await Task.Delay(1500, _token);
                    dump = await DumpAsync();
                }

                // The shade of a phone that has many notifications is longer than the screen, and the maker may fold a quiet notification
                // away: scroll down (up to 12 times) and, when our card is seen but folded, tap it open.
                var (width, height) = await _app.DisplaySizeAsync(_token);
                var openedCard = false;
                for (var scroll = 0; scroll < 12 && BackupServiceProbe.CenterOfNode(dump, text) is null; scroll++)
                {
                    if (!openedCard && BackupServiceProbe.CenterOfNode(dump, "Backing up photos") is { } card)
                    {
                        // Not a tap on the card (that opens the app and closes the shade), and not a short drag (the phone reads it as a tap, found in 3.8e):
                        // the small arrow of the card unfolds it. Gate 3.9c: the arrow is found in the dump (Android's "expand_button" on the title's line;
                        // on Android 16 it sits right of the title, and the old fixed spot "92 px above the title" hit empty space and closed the shade).
                        // The old spot is kept only for a phone whose dump has no such arrow.
                        var arrow = BackupServiceProbe.ExpandArrowFor(dump, "Backing up photos");
                        var (x, y) = arrow ?? ((int)(width * 0.87), card.Y - (int)(92 * width / 1080.0));
                        _run.Note(arrow is null
                            ? $"shade: no Expand arrow in the dump, tapping the old spot ({x}, {y})"
                            : $"shade: tapping the Expand arrow of our notification at ({x}, {y})");
                        await _adb.RunAsync(["shell", "input", "tap", $"{x}", $"{y}"], _token);
                        openedCard = true;
                    }
                    else
                    {
                        await _adb.RunAsync(["shell", "input", "swipe", $"{width / 2}", $"{(int)(height * 0.8)}", $"{width / 2}", $"{(int)(height * 0.3)}", "300"], _token);
                    }

                    await Task.Delay(900, _token);
                    var before = dump;
                    dump = await DumpAsync();
                    await SaveScreenAsync($"shade-scroll-{scroll}");
                    _run.Note($"shade scroll {scroll}: systemui in front: {dump.Contains("com.android.systemui", StringComparison.Ordinal)}, same as before: {dump == before}");
                    if (!dump.Contains("com.android.systemui", StringComparison.Ordinal))
                    {
                        // The shade closed (a swipe up at the end of a long list closes it): pull it down again and go on from its top.
                        await SaveScreenAsync($"shade-closed-{text}-{scroll}");
                        await _adb.RunAsync(["shell", "cmd", "statusbar", "expand-notifications"], _token);
                        await Task.Delay(1500, _token);
                        dump = await DumpAsync();
                    }
                }


                if (BackupServiceProbe.CenterOfNode(dump, text) is { } centre)
                {
                    await SaveScreenAsync($"shade-{text}");
                    await _adb.RunAsync(["shell", "input", "tap", centre.X.ToString(System.Globalization.CultureInfo.InvariantCulture), centre.Y.ToString(System.Globalization.CultureInfo.InvariantCulture)], _token);
                    await Task.Delay(800, _token);
                    await _adb.RunAsync(["shell", "cmd", "statusbar", "collapse"], _token);
                    return true;
                }

                await SaveScreenAsync($"shade-no-{text}-{attempt}");
                await _adb.RunAsync(["shell", "cmd", "statusbar", "collapse"], _token);
                await Task.Delay(800, _token);
            }

            return false;
        }
        finally
        {
            await _app.RestoreDoNotDisturbAsync(oldDnd, CancellationToken.None);
        }
    }

    private async Task StepB4BatteryAndWifiAsync()
    {
        var run = _run;
        run.Note("---- B4. The watchers: low battery pauses, and Wi-Fi only pauses on a network that costs money ----");
        var big = MakeBigPicture("PL38b-big-3.jpg", 441, BigMegabytes);
        await PushAsync(big);
        _proxy!.MaxBytesPerSecondToServer = 3 * Megabyte / 2;
        if (!await StartBackupAsync("B4"))
        {
            return;
        }

        var uploading = await WaitUploadingAsync(4 * Megabyte);
        run.Check(uploading is not null, "B4. The backup is uploading");

        // Battery 10 %, not charging (the system's own simulation; undone at the end of this step and in the clean-up).
        _touchedBattery = true;
        await UnplugAsync();
        await _adb.RunAsync(["shell", "dumpsys", "battery", "set", "level", "10"], _token);
        var paused = await WaitStatusAsync(s => s.IsPaused, TimeSpan.FromSeconds(40));
        run.Check(paused is not null && paused.Pause.Contains("Battery below 15", StringComparison.Ordinal), $"B4. Battery 10 % and not charging: the backup pauses ({paused?.Pause}; the app sees {paused?.Battery} %, charging {paused?.Charging})");
        await Task.Delay(2500, _token);
        var notification = await NotificationAsync();
        run.Check(notification is not null && notification.Contains("Backup paused", StringComparison.Ordinal), "B4. The notification says \"Backup paused\"");

        // What the app sent before the pause may still wait in the buffers of the phone and the link: that must drain first, then the measurement starts.
        var drain = await QuietLink.WaitAsync(() => _proxy.BytesToServer, time => Task.Delay(time, _token));
        run.Check(drain.Quiet, $"B4. The data that was already on its way has drained ({drain.Drained:N0} bytes, {drain.Windows} s; limit {QuietLink.Limit.TotalSeconds:0} s)");
        var before = _proxy.BytesToServer;
        await Task.Delay(4000, _token);
        var during = _proxy.BytesToServer - before;
        run.Check(during < 400_000, $"B4. While paused, (almost) nothing is sent ({during:N0} bytes in 4 s)");

        await _adb.RunAsync(["shell", "dumpsys", "battery", "reset"], _token);
        _touchedBattery = false;
        var resumed = await WaitStatusAsync(s => !s.IsPaused && s.Stage == "Uploading", TimeSpan.FromSeconds(60));
        run.Check(resumed is not null, "B4. Charger back: the backup goes on by itself (no tap)");

        if (_isEmulator)
        {
            // The emulator's phone data is a metered network: with Wi-Fi off the app must wait for Wi-Fi.
            _touchedWifi = true;
            await _adb.RunAsync(["shell", "svc", "wifi", "disable"], _token);
            var waiting = await WaitStatusAsync(s => s.IsPaused && s.Pause.Contains("Wi-Fi", StringComparison.Ordinal), TimeSpan.FromSeconds(40));
            run.Check(waiting is not null, $"B4. Wi-Fi off (network now {waiting?.Network}), \"Wi-Fi only\" on: the backup waits for Wi-Fi ({waiting?.Pause})");
            if (waiting is { Network: "Metered" })
            {
                await BackupCommandAsync("wifi-only off");
                var onData = await WaitStatusAsync(s => !s.IsPaused, TimeSpan.FromSeconds(40));
                run.Check(onData is not null, "B4. \"Wi-Fi and mobile data\" chosen: it goes on over the metered network at once");
                await BackupCommandAsync("wifi-only on");
                var again = await WaitStatusAsync(s => s.IsPaused, TimeSpan.FromSeconds(40));
                run.Check(again is not null, "B4. \"Wi-Fi only\" chosen again: it waits again");
            }

            await _adb.RunAsync(["shell", "svc", "wifi", "enable"], _token);
            _touchedWifi = false;
            var wifiBack = await WaitStatusAsync(s => !s.IsPaused && s.Network == "Unmetered", TimeSpan.FromSeconds(60));
            run.Check(wifiBack is not null, "B4. Wi-Fi back: the backup goes on by itself");
        }
        else
        {
            run.Note("B4. Wi-Fi is not switched off on a real phone by this check (that is Part D, with the owner); the pause rule is unit tested");
        }

        await WaitEndedAsync("B4", "Complete");
        CheckServerHas("B4", big);
        await AssertNothingHeldAsync("B4 (after the pauses)");
        await DropAsync(big);
    }

    // =====================================================================================================================
    // Part C
    // =====================================================================================================================

    private async Task StepC1ScreenOffAndDozeAsync()
    {
        var run = _run;
        run.Note("---- C1. Screen off, phone \"unplugged\", Doze forced: the upload goes on ----");
        var big = MakeBigPicture("PL38c-big-1.jpg", 451, BigMegabytes);
        await PushAsync(big);
        _proxy!.MaxBytesPerSecondToServer = 2 * Megabyte;
        if (!await StartBackupAsync("C1"))
        {
            return;
        }

        var uploading = await WaitUploadingAsync(4 * Megabyte);
        run.Check(uploading is not null, "C1. The backup is uploading");

        _touchedBattery = true;
        await UnplugAsync();
        await _adb.RunAsync(["shell", "dumpsys", "battery", "set", "level", "80"], _token);
        await _adb.RunAsync(["shell", "input", "keyevent", "KEYCODE_SLEEP"], _token);
        await Task.Delay(2000, _token);
        _touchedDoze = true;
        await _adb.RunAsync(["shell", "dumpsys", "deviceidle", "enable", "all"], _token);
        var forced = await _adb.RunAsync(["shell", "dumpsys", "deviceidle", "force-idle"], _token);
        run.Note($"C1. force-idle says: {forced.Trim().ReplaceLineEndings(" ")}");
        await Task.Delay(2000, _token);
        var deep = (await _adb.RunAsync(["shell", "dumpsys", "deviceidle", "get", "deep"], _token)).Trim();
        run.Check(deep == "IDLE", $"C1. Android is in deep Doze with the screen off (deviceidle: {deep})");

        var before = _proxy.BytesToServer;
        await Task.Delay(15_000, _token);
        var grown = _proxy.BytesToServer - before;
        var deepAfter = (await _adb.RunAsync(["shell", "dumpsys", "deviceidle", "get", "deep"], _token)).Trim();
        run.Check(grown > 10 * Megabyte, $"C1. During 15 s of Doze with the screen off the upload kept going ({grown / Megabyte} MB reached the server)");
        run.Check(deepAfter == "IDLE", $"C1. It was still in deep Doze at the end of the window ({deepAfter})");

        await _adb.RunAsync(["shell", "dumpsys", "deviceidle", "unforce"], _token);
        _touchedDoze = false;
        await _adb.RunAsync(["shell", "dumpsys", "battery", "reset"], _token);
        _touchedBattery = false;
        await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, _adb, _token);
        await WaitEndedAsync("C1", "Complete");
        CheckServerHas("C1", big);
        await AssertNothingHeldAsync("C1 (screen off + Doze)");
        await DropAsync(big);
    }

    private async Task StepC2SwipedAwayAsync()
    {
        var run = _run;
        run.Note("---- C2. The app is swiped away from the recent apps during a backup ----");
        var big = MakeBigPicture("PL38c-big-2.jpg", 461, BigMegabytes);
        await PushAsync(big);
        _proxy!.MaxBytesPerSecondToServer = (_isEmulator ? 1 : 3) * Megabyte; // the emulator keeps the service alive on a swipe: the upload must not end before the check has looked
        if (!await StartBackupAsync("C2"))
        {
            return;
        }

        var uploading = await WaitUploadingAsync(WholePieceMegabytes * Megabyte);
        run.Check(uploading is not null, "C2. The backup is uploading");
        var pidBefore = await _app.ProcessIdAsync(_token);

        await _app.PressHomeAsync(_token);
        await Task.Delay(1500, _token);
        var removed = false;
        for (var attempt = 1; attempt <= 3 && !removed; attempt++)
        {
            await _adb.RunAsync(["shell", "input", "keyevent", "KEYCODE_APP_SWITCH"], _token);
            await Task.Delay(1800, _token);
            if (attempt == 1)
            {
                await SaveScreenAsync("C2-recents");
            }

            var (width, height) = await _app.DisplaySizeAsync(_token);
            await _adb.RunAsync(["shell", "input", "swipe", $"{width / 2}", $"{(int)(height * (0.55 + 0.05 * attempt))}", $"{width / 2}", $"{(int)(height * 0.08)}", "220"], _token);
            await Task.Delay(1800, _token);
            var recents = await _adb.RunAsync(["shell", "dumpsys", "activity", "recents"], _token);
            removed = !RecentTasks.MayHaveTaskOf(recents, PhoneApp.PackageId);
            if (!removed)
            {
                var tasks = recents.Split((char)10).Where(l => l.Contains("* Recent #", StringComparison.Ordinal)).Select(l => l.Trim());
                run.Note($"C2. attempt {attempt}: still listed: {string.Join(" | ", tasks)}");
            }

            if (!removed)
            {
                await _app.PressHomeAsync(_token);
                await Task.Delay(1000, _token);
            }
        }

        run.Check(removed, "C2. The app's card was swiped away from the recent apps (the system no longer lists its task)");
        await Task.Delay(8000, _token);

        var pidAfter = await _app.ProcessIdAsync(_token);
        var before = _proxy.BytesToServer;
        await Task.Delay(6000, _token);
        var growing = _proxy.BytesToServer - before > Megabyte;
        run.Note($"C2. process before {pidBefore}, after {pidAfter}; upload still growing: {growing}");

        if (pidBefore is not null && pidAfter == pidBefore)
        {
            // The same process is still there: the app was NOT killed. Then the upload must still be going (never "it ended by itself").
            run.Check(growing, "C2. Stock Android behaviour: the foreground service survived the swipe, the upload went on");
            await _app.OpenFromLauncherAsync(_token);
            await Task.Delay(2000, _token);
            await WaitEndedAsync("C2", "Complete");
        }
        else
        {
            run.Check(true, "C2. The phone killed the app on the swipe (ColorOS style): detected and resumed (owner answer 11), see below");
            await _app.OpenFromLauncherAsync(_token);
            await Task.Delay(4000, _token);
            var stopAt = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            var whyNot = "";
            while (DateTime.UtcNow < stopAt && whyNot != "can start")
            {
                whyNot = await BackupCommandAsync("why-not", quiet: true);
                await Task.Delay(2000, _token);
            }

            var summary = await BackupCommandAsync("summary");
            run.Check(summary.Contains("interrupted=True", StringComparison.Ordinal), "C2. After the restart the app knows the last backup was stopped before it ended");
            await AssertNothingHeldAsync("C2 (after the kill)");
            run.Check(whyNot == "can start", $"C2. Backup may start again ({whyNot})");
            if (await StartBackupAsync("C2 resume"))
            {
                var resumed = await WaitStatusAsync(s => s.Stage == "Uploading" && s.Total > 0, TimeSpan.FromSeconds(90));
                run.Check(resumed is not null && resumed.Done > 0, $"C2. It goes on from the saved place ({resumed?.Done / 1024.0 / 1024:0.0} MB already there)");
                await WaitEndedAsync("C2 resume", "Complete");
            }
        }

        CheckServerHas("C2", big);
        await AssertNothingHeldAsync("C2 (end)");
        await DropAsync(big);
    }

    private async Task StepC3AndroidTimeLimitAsync()
    {
        var run = _run;
        run.Note("---- C3. Android's time limit for the service (Android 15+): shortened, then reached ----");
        if (_api < 35)
        {
            run.Note($"C3. Android {_api} has no time limit for dataSync services (it starts with Android 15, API 35): not run on this phone");
            return;
        }

        var big = MakeBigPicture("PL38c-big-3.jpg", 471, BigMegabytes);
        await PushAsync(big);
        _proxy!.MaxBytesPerSecondToServer = 2 * Megabyte;

        _touchedTimeLimit = true;
        await _adb.RunAsync(["shell", "device_config", "set_sync_disabled_for_tests", "persistent"], _token);
        await _adb.RunAsync(["shell", "device_config", "put", "activity_manager", "data_sync_fgs_timeout_duration", "20000"], _token);
        await _adb.RunAsync(["logcat", "-c"], _token);
        if (!await StartBackupAsync("C3"))
        {
            return;
        }

        var uploading = await WaitUploadingAsync(2 * Megabyte);
        run.Check(uploading is not null, "C3. The backup is uploading");
        await _app.PressHomeAsync(_token); // the limit counts while the app is not on the screen

        var ended = await WaitStatusAsync(s => s.IsIdle, TimeSpan.FromSeconds(120));
        run.Check(ended is not null && ended.LastKind == "Stopped" && ended.LastMessage.Contains("Android", StringComparison.Ordinal), $"C3. Android's limit was reached and the backup stopped cleanly, with its own words ({ended?.Last})");
        var crash = await _adb.RunAsync(["logcat", "-d", "-s", "AndroidRuntime:E", "ActivityManager:E"], _token);
        run.Check(!crash.Contains("did not stop", StringComparison.OrdinalIgnoreCase) && !crash.Contains("ForegroundServiceDidNotStop", StringComparison.OrdinalIgnoreCase) && !crash.Contains("FATAL", StringComparison.Ordinal), "C3. The service ended in time: no \"did not stop\" crash");
        run.Check(await ProcessAliveAsync(), "C3. The app is still alive");
        var notification = await NotificationAsync(EndedNotificationId);
        run.Check(notification is not null && notification.Contains("Backup ended", StringComparison.Ordinal), "C3. The answer (id 3802) says \"Backup ended\"");
        run.Check(await NotificationAsync() is null, "C3. The progress notification (id 3801, with its Stop button) is gone");
        await AssertNothingHeldAsync("C3 (Android's time limit)");

        await _adb.RunAsync(["shell", "device_config", "delete", "activity_manager", "data_sync_fgs_timeout_duration"], _token);
        await _adb.RunAsync(["shell", "device_config", "set_sync_disabled_for_tests", "none"], _token);
        _touchedTimeLimit = false;

        // The person opens the app again and taps Backup now: it goes on where it stopped.
        await _app.OpenFromLauncherAsync(_token);
        await Task.Delay(3000, _token);
        _proxy.MaxBytesPerSecondToServer = 4 * Megabyte;
        var stopAt = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        var whyNot = "";
        while (DateTime.UtcNow < stopAt && whyNot != "can start")
        {
            whyNot = await BackupCommandAsync("why-not", quiet: true);
            await Task.Delay(1500, _token);
        }

        if (await StartBackupAsync("C3 resume"))
        {
            await WaitEndedAsync("C3 resume", "Complete");
        }

        CheckServerHas("C3", big);
        await AssertNothingHeldAsync("C3 (resumed run)");
        await DropAsync(big);
    }

    // =====================================================================================================================
    // putting the phone back
    // =====================================================================================================================

    /// <summary>Everything the service parts may have changed on the device, undone (safe to run when nothing was changed).</summary>
    private async Task RestoreServicePartsAsync()
    {
        var run = _run;
        if (_proxy is not null)
        {
            _proxy.MaxBytesPerSecondToServer = 0;
        }

        try
        {
            await _adb.RunAsync(["shell", "dumpsys", "battery", "reset"], CancellationToken.None);
            await _adb.RunAsync(["shell", "dumpsys", "deviceidle", "unforce"], CancellationToken.None);
            if (_touchedWifi)
            {
                await _adb.RunAsync(["shell", "svc", "wifi", "enable"], CancellationToken.None);
            }

            if (_touchedTimeLimit)
            {
                await _adb.RunAsync(["shell", "device_config", "delete", "activity_manager", "data_sync_fgs_timeout_duration"], CancellationToken.None);
                await _adb.RunAsync(["shell", "device_config", "set_sync_disabled_for_tests", "none"], CancellationToken.None);
            }

            if (_touchedBattery || _touchedDoze || _touchedWifi || _touchedTimeLimit || _backupCommandId > 1000)
            {
                var battery = await _adb.RunAsync(["shell", "dumpsys", "battery"], CancellationToken.None);
                run.Check(!battery.Contains("UPDATES STOPPED", StringComparison.OrdinalIgnoreCase), "The battery simulation is off (the phone shows its real battery again)");
                var deep = (await _adb.RunAsync(["shell", "dumpsys", "deviceidle", "get", "deep"], CancellationToken.None)).Trim();
                run.Check(deep != "IDLE", $"Doze is not forced any more (deviceidle: {deep})");
                await _adb.RunAsync(["shell", "input", "keyevent", "KEYCODE_WAKEUP"], CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is VisualCheckException or IOException or OperationCanceledException)
        {
            run.Check(false, $"The battery, Doze or Wi-Fi settings could not be put back: {ex.Message}");
        }
    }
}

public sealed partial class PhoneBackupAccessCheck
{
    /// <summary>
    /// The system's "unplug" simulation. On some phones (the Oppo, ColorOS 13) <c>unplug</c> alone leaves the battery status at "charging",
    /// so the status is set to "discharging" too. Undone by <c>dumpsys battery reset</c>.
    /// </summary>
    private async Task UnplugAsync()
    {
        await _adb.RunAsync(["shell", "dumpsys", "battery", "unplug"], _token);
        await _adb.RunAsync(["shell", "dumpsys", "battery", "set", "status", "3"], _token);
    }
}
