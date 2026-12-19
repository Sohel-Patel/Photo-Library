using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.8e, the final gate of check 3.8: <b>B7b</b> ("Try again" for an item the server refused, on the phone), <b>Part D</b> (the REAL Wi-Fi
/// switched off and on in the middle of an upload, over port 5081) and <b>Part R</b> (the Release app, driven with <c>uiautomator dump</c> and real
/// taps; see <c>PhoneBackupAccessCheck.Release.cs</c>).
/// </summary>
public sealed partial class PhoneBackupAccessCheck
{
    private bool _backupPrepared;

    /// <summary>The port of Part D: the owner's Windows Firewall rule "PhotoLibrary check 5081" (Private networks only) lets the phone in on it.</summary>
    private const int WifiCheckPort = 5081;

    // =====================================================================================================================
    // B7b: "Try again"
    // =====================================================================================================================

    private async Task StepB7bTryAgainAsync()
    {
        var run = _run;
        run.Note("---- B7b. \"Try again\" for a file the server refused ----");
        var d = _d;
        var refused = Describe(MakePictureWithPlace("PL38e-refused.jpg", 561), hasPlace: true, isVideo: false);
        await PushAsync(refused);

        if (!(d.HasPage && await d.WaitAsync("backup-page", 5)) && !await OpenBackupTabFreshAsync("B7b"))
        {
            return;
        }

        await d.OpenTabAsync("photos");
        await d.OpenTabAsync("backup");
        run.Check(await WaitStartEnabledAsync(90), "B7b. \"Backup now\" can be tapped");

        // The go-between answers every "start an upload" with a 400 of its own: the server "refuses" the file three times in a row.
        _proxy!.RefuseUploadStarts = true;
        await d.TapAsync("[data-testid=backup-start]");
        run.Check(await WaitRunCompleteAsync(180, FinishedOneNotAccepted), "B7b. The run ends although the server refuses the file (the honest headline: the refused file is Not accepted)");
        _proxy.RefuseUploadStarts = false;
        run.Check(_proxy.RefusedStarts >= 3, $"B7b. The server's 400 was answered {_proxy.RefusedStarts} times (the engine tries three times)");
        await d.WaitConditionAsync("document.querySelector('[data-testid=count-not-accepted]') !== null", TimeSpan.FromSeconds(20));
        run.Check(await CountOfAsync("not-accepted") >= 1, $"B7b. \"Not accepted\" counts the refused file ({await CountOfAsync("not-accepted")})");
        await d.ShotAsync("B7b-counts");

        await OpenListAsync("not-accepted", "B7b");
        const string rowSelector = "[data-testid=backup-row][data-name=\"PL38e-refused.jpg\"]";
        run.Check(await d.Page.EvaluateAsync<bool>($"() => document.querySelector('{rowSelector}') !== null"), "B7b. The refused file is on the \"Not accepted\" list");
        var buttonText = await d.Page.EvaluateAsync<string?>($"() => document.querySelector('{rowSelector} [data-testid=backup-row-button]')?.textContent?.trim() ?? null");
        run.Check(buttonText == "Try again", $"B7b. Its row has the button \"Try again\" ({buttonText ?? "none"})");
        var explain = await d.Page.EvaluateAsync<string?>($"() => document.querySelector('{rowSelector} [data-testid=backup-row-explain]')?.textContent?.trim() ?? null");
        run.Note($"B7b. the row's words: \"{explain ?? "(none, the page's introduction says it)"}\"");
        run.Check(await TextOfAsync("backup-list-all") is { } all && all.Contains("Try all again", StringComparison.Ordinal), $"B7b. The list has \"Try all again\" ({await TextOfAsync("backup-list-all")})");
        await d.ShotAsync("B7b-list-refused");

        // The server is fine again (the go-between passes everything on). A real tap on "Try again": no question, the file goes back to waiting.
        await d.TapAsync($"{rowSelector} [data-testid=backup-row-button]");
        run.Check(!await d.WaitAsync("confirm-dialog", 2), "B7b. \"Try again\" asks no question (it can be undone: nothing is lost)");
        run.Check(await WaitTextAsync("backup-list-message", "will be backed up at the next Backup now", 30), $"B7b. The answer: \"{await TextOfAsync("backup-list-message")}\"");
        await d.ShotAsync("B7b-after-try-again");
        var stillThere = await d.Page.EvaluateAsync<bool>($"() => document.querySelector('{rowSelector}') !== null");
        run.Check(!stillThere, "B7b. The file left the \"Not accepted\" list");
        await BackToBackupTabAsync("B7b");
        run.Check(await CountOfAsync("waiting") >= 1, $"B7b. The file is waiting for the next backup ({await CountOfAsync("waiting")})");

        await d.TapAsync("[data-testid=backup-start]");
        run.Check(await WaitRunCompleteAsync(300), "B7b. \"Backup now\" sends it: Backup complete");
        CheckServerHas("B7b", refused);
        run.Check(await CountOfAsync("waiting") == 0, "B7b. Nothing is waiting any more");
        await d.ShotAsync("B7b-complete");
        await AssertNothingHeldAsync("B7b");
        await DropAsync(refused);
    }

    // =====================================================================================================================
    // Part D: the real Wi-Fi
    // =====================================================================================================================

    /// <summary>The address of this computer on the phone's own network (same first three numbers as the phone's Wi-Fi address), or null.</summary>
    internal static string? PcAddressOnTheNetworkOf(string phoneAddress, IEnumerable<string> pcAddresses)
    {
        var prefix = phoneAddress[..(phoneAddress.LastIndexOf('.') + 1)];
        return pcAddresses.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.Ordinal) && a != phoneAddress);
    }

    private static IEnumerable<string> PcAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => a.Address.ToString());

    private async Task PartDAsync()
    {
        var run = _run;
        run.Note($"---- Part D: the real Wi-Fi switched off and on in the middle of an upload (over port {WifiCheckPort}) ----");
        if (_isEmulator)
        {
            run.Skip("Part D needs a real phone on the home Wi-Fi (the emulator has a pretend network)");
            return;
        }

        if (_native)
        {
            run.Skip("Part D needs the app's page to log in; this phone's WebView is too old");
            return;
        }

        var phoneAddress = await _app.WifiAddressAsync(_token);
        if (phoneAddress is null)
        {
            run.Check(false, "D. The phone has a Wi-Fi address (it must be on the home Wi-Fi)");
            return;
        }

        var pcAddress = PcAddressOnTheNetworkOf(phoneAddress, PcAddresses());
        run.Check(pcAddress is not null, $"D. This computer is on the phone's network (phone {phoneAddress}, computer {pcAddress ?? "not found"})");
        if (pcAddress is null)
        {
            return;
        }

        LinkProxy lan;
        try
        {
            lan = new LinkProxy(WifiCheckPort) { Target = _server!.Address.Port };
            lan.Start();
        }
        catch (SocketException ex)
        {
            run.Check(false, $"D. Port {WifiCheckPort} is free on this computer ({ex.Message})");
            return;
        }

        await using var _ = lan;
        try
        {
            if (!await _app.IsInFrontAsync(_token))
            {
                await _app.OpenFromLauncherAsync(_token);
            }

            // The app joins the server by its address on the home network, through the firewall rule: nothing goes over the USB cable any more.
            await LogInAsync($"{pcAddress}:{WifiCheckPort}");
            run.Check(lan.BytesToServer > 0, $"D. The app reached the server over the home Wi-Fi ({lan.BytesToServer:N0} bytes through port {WifiCheckPort}, firewall rule works)");
            await _d.CloseViewAsync();
            await _app.StopAsync(_token);
            await _app.OpenFromLauncherAsync(_token);
            await Task.Delay(3000, _token);
            await _adb.RunAsync(["logcat", "-c"], _token);
            var whyNot = "";
            var stop = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            while (DateTime.UtcNow < stop && whyNot != "can start")
            {
                whyNot = await BackupCommandAsync("why-not", quiet: true);
                if (whyNot != "can start")
                {
                    await Task.Delay(2000, _token);
                }
            }

            run.Check(whyNot == "can start", $"D. \"Backup now\" may start over the Wi-Fi address ({whyNot})");
            if (whyNot != "can start")
            {
                return;
            }

            var big = MakeBigPicture("PL38e-wifi.jpg", 571, BigMegabytes);
            await PushAsync(big);
            _proxy!.MaxBytesPerSecondToServer = 0;
            lan.MaxBytesPerSecondToServer = 3 * Megabyte;
            var usbBefore = _proxy.BytesToServer;
            if (!await StartBackupAsync("D"))
            {
                return;
            }

            var uploading = await WaitUploadingAsync(WholePieceMegabytes * Megabyte);
            run.Check(uploading is not null, $"D. The backup is uploading over the Wi-Fi ({uploading?.Sent / Megabyte} MB sent)");
            run.Check(_proxy.BytesToServer - usbBefore < 2 * Megabyte, $"D. Nothing of it goes over the USB cable ({_proxy.BytesToServer - usbBefore:N0} bytes)");

            // The real Wi-Fi goes off. The USB cable stays: adb still works.
            _touchedWifi = true;
            var off = await _adb.RunAsync(["shell", "svc", "wifi", "disable"], _token);
            await Task.Delay(2000, _token);
            var wifiState = await _adb.RunAsync(["shell", "dumpsys wifi | grep -m1 -i \"Wi-Fi is\""], _token);
            run.Check(wifiState.Contains("disabled", StringComparison.OrdinalIgnoreCase), $"D. The phone's Wi-Fi is really off ({wifiState.Trim()}; svc says \"{off.Trim()}\")");
            var paused = await WaitStatusAsync(s => s.IsPaused, TimeSpan.FromSeconds(60));
            run.Check(paused is not null && paused.Pause.Contains("Wi-Fi", StringComparison.Ordinal), $"D. With \"Wi-Fi only\" on, the backup pauses and says why ({paused?.Pause}; network {paused?.Network})");
            await Task.Delay(2500, _token);
            var notification = await NotificationAsync();
            run.Check(notification is not null && notification.Contains("Backup paused", StringComparison.Ordinal), "D. The notification says \"Backup paused\"");
            await SaveScreenAsync("D-wifi-off");
            var atOff = lan.BytesToServer;
            await Task.Delay(5000, _token);
            var whilePaused = lan.BytesToServer - atOff;
            run.Check(whilePaused < 400_000, $"D. While the Wi-Fi is off, (almost) nothing is sent ({whilePaused:N0} bytes in 5 s)");

            // The real Wi-Fi comes back: no tap, the upload goes on from where it was.
            await _adb.RunAsync(["shell", "svc", "wifi", "enable"], _token);
            _touchedWifi = false;
            var resumedAt = DateTime.UtcNow;
            var resumed = await WaitStatusAsync(s => !s.IsPaused && s.Stage == "Uploading", TimeSpan.FromSeconds(120));
            run.Check(resumed is not null, $"D. Wi-Fi back: the backup goes on by itself, no tap ({(DateTime.UtcNow - resumedAt).TotalSeconds:0} s)");
            await SaveScreenAsync("D-wifi-back");
            lan.MaxBytesPerSecondToServer = 0;
            await WaitEndedAsync("D", "Complete");
            CheckServerHas("D", big);
            // Only THIS file counts (gate 3.9c, attempt 7: the bytes of the whole port also held other uploads). The server's own log says how it
            // was started and where each piece began: one start, taken up again from a saved place above 0, no piece twice.
            var summary = UploadLogReader.ForFile(_server!.ReadLog(), big.Size);
            run.Note($"D. all bytes through port {WifiCheckPort} (every upload, for information): {lan.BytesToServer:N0}");
            var lockedAnswers = UploadLogReader.ExplainFile(_server!.ReadLog(), big.Size).Count(l => l.Contains("answer 423", StringComparison.Ordinal));
            run.Note($"D. the server answered 423 Locked {lockedAnswers} time(s) to this file (it still held the cut request; the app must wait, not start over)");
            if (!summary.WentOnFromItsSavedPlace)
            {
                // Added in the 4.3 gate: show exactly what happened to THIS file, so a failure can be understood from the output alone.
                run.Note($"D. diagnosis: Wi-Fi was switched back on at {resumedAt.ToLocalTime():HH:mm:ss} (the times below are this computer's clock)");
                foreach (var line in UploadLogReader.ExplainFile(_server!.ReadLog(), big.Size))
                {
                    run.Note("D. server log of the big file: " + line);
                }

                var phoneLog = await _adb.RunAsync(["logcat", "-d", "-v", "time", "-s", "PhotoLibrary:V", "AndroidRuntime:E"], _token);
                foreach (var line in phoneLog.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).TakeLast(30))
                {
                    run.Note("D. phone log: " + line);
                }
            }

            run.Check(summary.WentOnFromItsSavedPlace,
                $"D. The upload went on from its saved place, not from the start ({big.Size:N0} byte file: {summary.Starts} start(s), taken up again at {string.Join(", ", summary.ResumeOffsets.Select(o => o.ToString("N0", CultureInfo.InvariantCulture)))}, {summary.RepeatedPieces} piece(s) sent twice, last piece began at {summary.LastOffset:N0})");
            await AssertNothingHeldAsync("D (after the Wi-Fi was off and on)");
            await DropAsync(big);
        }
        finally
        {
            if (_touchedWifi)
            {
                await _adb.RunAsync(["shell", "svc", "wifi", "enable"], CancellationToken.None);
                _touchedWifi = false;
            }

            lan.MaxBytesPerSecondToServer = 0;
        }

        var wifiAgain = await _app.WifiAddressAsync(_token);
        for (var i = 0; i < 20 && wifiAgain is null; i++)
        {
            await Task.Delay(1000, _token);
            wifiAgain = await _app.WifiAddressAsync(_token);
        }

        run.Check(wifiAgain is not null, $"D. The phone's Wi-Fi is on again ({wifiAgain})");
    }
}
