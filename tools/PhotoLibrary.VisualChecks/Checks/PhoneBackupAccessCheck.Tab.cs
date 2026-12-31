using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.8d, check 3.8 <b>Part B, steps B5 to B12</b>: the real Backup TAB, driven with real finger taps and read through the page's debug link
/// (the earlier steps of part B drive the backup by Debug commands; these use the screens a person uses):
/// B5 the bottom bar with 4 tabs and the idle Backup tab; B6 "Backup now", progress, Stop, "Backup now" again, "Backup complete", the counts;
/// B7 the three lists (Not accepted, Too big, Deleted on the server) with their rows, words and buttons, "Back up again" (asked first, Back
/// cancels) and the photo going back to the server; B8 the Wi-Fi setting; B9 the battery help card after the app was killed during a backup;
/// B10 log out and "Change server" stop a running backup first.
/// Part A also gets A6: the old-WebView message (a Debug-only file makes the app believe it has an old WebView).
/// </summary>
public sealed partial class PhoneBackupAccessCheck
{
    private const string OtherServerName = "Other backup PC";
    private readonly List<CopyServer> _stoppedServers = [];
    private const string ServerLimitMb = "20";

    // =====================================================================================================================
    // small helpers that read the Backup tab
    // =====================================================================================================================

    private Task<string?> TextOfAsync(string testId) =>
        _d.Page.EvaluateAsync<string?>($"() => document.querySelector('[data-testid={testId}]')?.textContent?.trim() ?? null");

    private Task<string?> AttributeOfAsync(string testId, string attribute) =>
        _d.Page.EvaluateAsync<string?>($"() => document.querySelector('[data-testid={testId}]')?.getAttribute({JsonSerializer.Serialize(attribute)}) ?? null");

    /// <summary>Waits until the text of an element contains <paramref name="contains"/>.</summary>
    private Task<bool> WaitTextAsync(string testId, string contains, int seconds) =>
        _d.WaitConditionAsync($"(document.querySelector('[data-testid={testId}]')?.textContent ?? '').includes({JsonSerializer.Serialize(contains)})", TimeSpan.FromSeconds(seconds));

    /// <summary>
    /// After a tap on "Backup now": waits until the run has started (the Stop button is there; a run too short to see is tolerated) and then ended as
    /// "Backup complete". Reading the headline alone would match the OLD "Backup complete" of the run before.
    /// </summary>
    /// <summary>The headline of a finished run that left ONE item "Not accepted" (the app's <c>BackupRunResult.FinishedWithNotAccepted(1)</c>; a test keeps them the same).</summary>
    public const string FinishedOneNotAccepted = "Backup finished · 1 item could not be backed up";

    private async Task<bool> WaitRunCompleteAsync(int seconds, string headline = "Backup complete")
    {
        // Gate 3.9c: a run that left items "Not accepted" ends with "Backup finished · N item(s) could not be backed up", not "Backup complete".
        await _d.WaitAsync("backup-stop", 25);
        return await _d.WaitConditionAsync(
            "document.querySelector('[data-testid=backup-stop]') === null && (document.querySelector('[data-testid=backup-headline]')?.textContent ?? '').includes(" + System.Text.Json.JsonSerializer.Serialize(headline) + ")",
            TimeSpan.FromSeconds(seconds));
    }

    private Task<bool> WaitGoneAsync(string testId, int seconds = 20) =>
        _d.WaitConditionAsync($"document.querySelector('[data-testid={testId}]') === null", TimeSpan.FromSeconds(seconds));

    /// <summary>Waits until "Backup now" can be tapped (logged in, all allowed, the server is on as the app sees it).</summary>
    private Task<bool> WaitStartEnabledAsync(int seconds = 60) =>
        _d.WaitConditionAsync("(() => { const b = document.querySelector('[data-testid=backup-start]'); return b !== null && !b.disabled; })()", TimeSpan.FromSeconds(seconds));

    private async Task<int> CountOfAsync(string id)
    {
        var text = await AttributeOfAsync($"count-{id}", "data-count");
        return text is null ? -1 : int.Parse(text, CultureInfo.InvariantCulture);
    }

    /// <summary>Starts the app (the saved login stays), waits for Photos and opens the Backup tab with a real tap.</summary>
    private async Task<bool> OpenBackupTabFreshAsync(string label)
    {
        await _d.CloseViewAsync();
        await _app.StopAsync(_token);
        await _d.StartAppAsync();
        if (!await _d.WaitAsync("tab-photos", 40))
        {
            _run.Check(false, $"{label}: the app starts on Photos (the login survived)");
            return false;
        }

        var opened = await _d.OpenTabAsync("backup");
        _run.Check(opened, $"{label}: a tap on the Backup tab opens it");
        return opened;
    }

    private async Task<(HttpClient Http, DevApi Api)> PcApiForTabAsync()
    {
        var http = new HttpClient { BaseAddress = _server!.Address, Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.Add("X-Check-On-The-Server-PC", "1"); // see check 5.4
        return (http, await DevApi.LoginAsync(http, _credentials, _token));
    }

    /// <summary>Stops the server (a power cut) and starts a new one on the SAME library; the go-between follows it.</summary>
    private async Task RestartServerAsync(IReadOnlyList<string> arguments)
    {
        await _server!.StopKeepingCopyAsync();
        _stoppedServers.Add(_server);
        _server = await CopyServer.StartAsync(_repoRoot, _copy!, arguments, _token);
        _proxy!.Target = _server.Address.Port;
    }

    // =====================================================================================================================
    // B5 to B12
    // =====================================================================================================================

    private async Task StepsBackupTabAsync()
    {
        var run = _run;
        // PL_CHECK_38_TAB_STEPS=B5a,B11 runs only those steps of the tab (for hunting a failure; not a formal run).
        var onlySteps = (Environment.GetEnvironmentVariable("PL_CHECK_38_TAB_STEPS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _proxy!.MaxBytesPerSecondToServer = 0;
        foreach (var (name, step) in new (string, Func<Task>)[]
        {
            ("B5", StepB5TheTabAsync),
            ("B5a", StepB5aRightAfterARestartAsync),
            ("B6", StepB6RunStopAndCompleteAsync),
            ("B7", StepB7ListsAsync),
            ("B7b", StepB7bTryAgainAsync),
            ("B8", StepB8WifiSettingAsync),
            ("B9", StepB9BatteryCardAsync),
            ("B10", StepB10LogOutAndChangeServerAsync),
            ("B11", StepB11NotificationOpensTheTabAsync),
            ("B12", StepB12BackupChoiceAsync),
            ("B13", StepB13AutomaticBackupAsync),
        })
        {
            if (onlySteps.Length > 0 && !onlySteps.Contains(name))
            {
                continue;
            }

            try
            {
                await GuardTestFilesAsync(step);
            }
            catch (Exception ex) when (ex is VisualCheckException or Microsoft.Playwright.PlaywrightException or TimeoutException)
            {
                // One step that cannot go on must not hide the others.
                run.Check(false, $"{name}: the step could not go on: {ex.Message.Split('\n')[0]}");
                if (_d.HasPage)
                {
                    await _d.ShotAsync($"{name}-stopped");
                }
            }
            finally
            {
                _proxy.MaxBytesPerSecondToServer = 0;
            }
        }

        await _d.CloseViewAsync();
    }

    private async Task StepB5TheTabAsync()
    {
        var run = _run;
        run.Note("---- B5. The bottom bar has 4 tabs, and the Backup tab when nothing is going on ----");
        if (!await OpenBackupTabFreshAsync("B5"))
        {
            return;
        }

        var d = _d;
        var labels = await d.Page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('[data-testid=bottom-bar] .bottom-tab span')].map(e => e.textContent)");
        run.Check(labels.SequenceEqual(["Photos", "Backup", "Trash", "Settings"]), $"B5. The bottom bar has the four tabs in this order: {string.Join(", ", labels)}");
        var small = await d.Page.EvaluateAsync<int>("() => [...document.querySelectorAll('[data-testid=bottom-bar] .bottom-tab')].filter(t => t.getBoundingClientRect().width < 44 || t.getBoundingClientRect().height < 44).length");
        run.Check(small == 0, "B5. Every tab is at least 44 x 44 CSS pixels (a finger can hit it)");
        run.Check(await AttributeOfAsync("tab-backup", "aria-current") == "page", "B5. The Backup tab is the one lit");
        run.Check(await d.RelativeAddressAsync() == "backup", "B5. The address is backup");
        run.Check(await d.ExistsAsync("server-chip"), "B5. The server chip (on / off) is on the page");

        run.Check(await WaitStartEnabledAsync(), "B5. \"Backup now\" can be tapped (logged in, all allowed, the server is on)");
        var headline = await TextOfAsync("backup-headline");
        run.Note($"B5. headline: \"{headline}\"");
        run.Check(!string.IsNullOrWhiteSpace(headline), "B5. The main card has a headline");
        run.Check(!await d.ExistsAsync("backup-stop") && !await d.ExistsAsync("backup-bar"), "B5. No Stop button and no bar while nothing is going on");
        run.Check(await d.ExistsAsync("count-backed-up") && await d.ExistsAsync("count-waiting"), "B5. The counts \"Backed up\" and \"Waiting\" are there");
        run.Check(!await d.ExistsAsync("backup-setup-card") && await d.ExistsAsync("backup-permissions-link"), "B5. Everything is allowed: no \"Set up backup\" card, but a quiet \"Permissions\" button");
        run.Check(await d.Page.EvaluateAsync<bool>("() => document.querySelector('[data-testid=backup-wifi-only]').checked"), "B5. \"Wi-Fi only\" is chosen by default");
        run.Check(await TextOfAsync("backup-wifi-hint") is { } hint && hint.Contains("mobile data", StringComparison.Ordinal), "B5. The Wi-Fi setting explains itself");
        run.Check(await d.Page.EvaluateAsync<bool>("() => !document.querySelector('.error-box') && !document.querySelector('[role=alert]')"), "B5. No red error box");
        await d.ShotAsync("B5-backup-tab-idle");
    }

    private async Task StepB6RunStopAndCompleteAsync()
    {
        var run = _run;
        run.Note("---- B6. Backup now, progress, Stop, Backup now again, Backup complete ----");
        var d = _d;
        var small = new[]
        {
            Describe(MakePictureWithPlace("PL38b-tab-1.jpg", 511), hasPlace: true, isVideo: false),
            Describe(MakePictureWithoutPlace("PL38b-tab-2.jpg", 512), hasPlace: false, isVideo: false),
            Describe(MakePictureWithoutPlace("PL38b-tab-3.jpg", 513), hasPlace: false, isVideo: false), // five files with the big one: B6 counts them
            Describe(MakePictureWithoutPlace("PL38b-tab-4.jpg", 514), hasPlace: false, isVideo: false),
        };
        var big = MakeBigPicture("PL38b-big-2.jpg", 521, BigMegabytes);
        foreach (var file in small.Append(big))
        {
            await PushAsync(file);
        }

        if (!await d.WaitAsync("backup-page", 5) && !await OpenBackupTabFreshAsync("B6"))
        {
            return;
        }

        await d.OpenTabAsync("photos");
        await d.OpenTabAsync("backup"); // the page reads the list again when it opens
        run.Check(await WaitStartEnabledAsync(), "B6. \"Backup now\" can be tapped");

        _proxy!.MaxBytesPerSecondToServer = 3 * Megabyte;
        await d.TapAsync("[data-testid=backup-start]");
        run.Check(await d.WaitAsync("backup-stop", 30), "B6. A real tap on \"Backup now\": the Stop button and the bar appear");
        run.Check(await WaitTextAsync("backup-headline", "Sending ", 120), "B6. The headline reaches \"Sending x of y\" after the files were checked");
        run.Check(await WaitTextAsync("backup-detail", "PL38b-big-2.jpg", 120), "B6. The card names the file that is being sent");
        var headline = await TextOfAsync("backup-headline");
        run.Check(headline is not null && headline.StartsWith("Sending ", StringComparison.Ordinal), $"B6. The headline says what happens: \"{headline}\"");
        var first = await AttributeOfAsync("backup-bar", "aria-valuenow");
        await Task.Delay(3000, _token);
        var second = await AttributeOfAsync("backup-bar", "aria-valuenow");
        run.Check(int.TryParse(first, out var a) && int.TryParse(second, out var b) && b > a, $"B6. The bar moves while the file is sent ({first} % then {second} %)");
        run.Check(await TextOfAsync("backup-detail") is { } detail && detail.Contains(" of ", StringComparison.Ordinal) && detail.Contains("/s", StringComparison.Ordinal), "B6. The card shows the size sent and the speed");
        run.Check(!await d.ExistsAsync("backup-start"), "B6. \"Backup now\" is not offered while a backup runs");
        run.Check(await ServiceRunningAsync(), "B6. The foreground service is running (the tab started it)");
        await d.ShotAsync("B6-backup-running");

        // Stop with a real finger.
        await d.TapAsync("[data-testid=backup-stop]");
        run.Check(await d.WaitAsync("backup-start", 40), "B6. A real tap on Stop ends the run: \"Backup now\" is back");
        var stopped = await TextOfAsync("backup-headline");
        run.Check(stopped is not null && stopped.Contains("not backed up yet", StringComparison.Ordinal), $"B6. The headline says that items are still waiting: \"{stopped}\"");
        run.Check(await TextOfAsync("backup-detail") is { } why && why.Contains("Backup stopped", StringComparison.Ordinal), "B6. The card says the backup was stopped and goes on from here");
        run.Check(await CountOfAsync("waiting") > 0, "B6. The count \"Waiting\" is not zero");
        await d.ShotAsync("B6-backup-stopped");
        await AssertNothingHeldAsync("B6 (Stop in the app)");

        // Again, without the speed limit: it goes on and ends as complete.
        _proxy.MaxBytesPerSecondToServer = 0;
        await d.TapAsync("[data-testid=backup-start]");
        run.Check(await WaitRunCompleteAsync(300), "B6. \"Backup now\" again: the headline says \"Backup complete\"");
        var done = await TextOfAsync("backup-headline");
        run.Note($"B6. headline at the end: \"{done}\"");
        run.Check(await CountOfAsync("waiting") == 0, "B6. The count \"Waiting\" is 0");
        run.Check(await CountOfAsync("backed-up") >= 5, $"B6. The count \"Backed up\" holds what was sent ({await CountOfAsync("backed-up")})");
        run.Check(!await d.ExistsAsync("count-not-accepted") && !await d.ExistsAsync("count-too-big") && !await d.ExistsAsync("count-deleted-on-the-server"), "B6. The counts that are zero (not accepted, too big, deleted) are not drawn");
        CheckServerHas("B6", [.. small, big]);
        await d.ShotAsync("B6-backup-complete");
        await AssertNothingHeldAsync("B6 (Complete)");
        await DropAsync(big);
    }

    private async Task StepB7ListsAsync()
    {
        var run = _run;
        run.Note("---- B7. The three lists: Not accepted, Too big, Deleted on the server ----");
        var d = _d;

        // A photo that is deleted forever on the server before the phone sends it.
        var gone = Describe(MakePictureWithPlace("PL38b-gone.jpg", 531), hasPlace: true, isVideo: false);
        var (http, api) = await PcApiForTabAsync();
        using (http)
        {
            await TusUpload.UploadAsync(http, gone.LocalPath, new DateTime(2024, 6, 1, 12, 0, 0, DateTimeKind.Utc), _token);
            Guid? id = null;
            foreach (var month in await api.GetMonthsAsync(_token))
            {
                id ??= (await api.GetMonthAsync(month, _token)).FirstOrDefault(a => a.OriginalFileName == gone.Name)?.Id;
            }

            if (id is null)
            {
                throw new VisualCheckException("The server has no PL38b-gone.jpg after the upload.");
            }

            await api.MoveToTrashAsync(id.Value, _token);
            using var purge = await http.DeleteAsync($"api/v1/trash/{id.Value:D}", _token);
            run.Check(purge.IsSuccessStatusCode, $"B7. PL38b-gone.jpg was uploaded and deleted forever on the server ({(int)purge.StatusCode})");
            var listed = false;
            for (var i = 0; i < 20 && !listed; i++)
            {
                listed = (await api.CheckAssetsAsync([gone.Sha], _token)).DeletedOnServer.Contains(gone.Sha);
                if (!listed)
                {
                    await Task.Delay(500, _token);
                }
            }

            run.Check(listed, "B7. The server lists it as deleted forever");
        }

        // A file bigger than the server's limit, and a kind of file the server does not keep (the bytes of a picture with the name of a video format it does not take).
        var huge = MakeBigPicture("PL38b-huge.jpg", 541, 25);
        var oddPath = Path.Combine(_tempFolder, "PL38b-clip.avi");
        File.Copy(MakePictureWithPlace("PL38b-clip-source.jpg", 551), oddPath, overwrite: true);
        var odd = Describe(oddPath, hasPlace: true, isVideo: true);
        foreach (var file in new[] { gone, huge, odd })
        {
            await PushAsync(file);
        }

        await RestartServerAsync(["--MaxUploadSizeMb", ServerLimitMb]);
        run.Check(true, $"B7. The server runs again on the same library with a file limit of {ServerLimitMb} MB");

        await d.OpenTabAsync("photos");
        await d.OpenTabAsync("backup");
        run.Check(await WaitStartEnabledAsync(90), "B7. \"Backup now\" can be tapped when the server is back (the chip noticed)");
        await d.TapAsync("[data-testid=backup-start]");
        run.Check(await WaitRunCompleteAsync(300, FinishedOneNotAccepted), $"B7. The backup ends as \"{FinishedOneNotAccepted}\" (gate 3.9c: not only \"Backup complete\" when an item is not sent)");

        // The owner's hand test (2026-12-29): after exactly this ending the progress notification with its Stop button stayed for 10 minutes.
        var shade = "";
        for (var i = 0; i < 10; i++)
        {
            shade = await _adb.RunAsync(["shell", "dumpsys", "notification", "--noredact"], _token);
            if (BackupServiceProbe.NotificationBlock(shade, PhoneApp.PackageId, 3801) is null)
            {
                break;
            }

            await Task.Delay(1000, _token);
        }

        run.Check(BackupServiceProbe.NotificationBlock(shade, PhoneApp.PackageId, 3801) is null, "B7. The progress notification (id 3801, with its Stop button) is gone after the run");
        var answer = BackupServiceProbe.NotificationBlock(shade, PhoneApp.PackageId, 3802);
        run.Check(answer is not null && answer.Contains("Backup finished", StringComparison.Ordinal) && !answer.Contains("\"Stop\"", StringComparison.Ordinal),
            "B7. The answer (id 3802) says \"Backup finished\" and has no Stop button");
        await _d.WaitConditionAsync("document.querySelector('[data-testid=count-not-accepted]')?.getAttribute('data-count') === '1'", TimeSpan.FromSeconds(20));
        run.Check(await CountOfAsync("not-accepted") == 1, $"B7. \"Not accepted\" counts 1 ({await CountOfAsync("not-accepted")})");
        run.Check(await CountOfAsync("too-big") == 1, $"B7. \"Too big\" counts 1 ({await CountOfAsync("too-big")})");
        run.Check(await CountOfAsync("deleted-on-the-server") == 1, $"B7. \"Deleted on the server\" counts 1 ({await CountOfAsync("deleted-on-the-server")})");
        await d.ShotAsync("B7-counts");

        // ---- Too big ----
        await OpenListAsync("too-big", "B7");
        await CheckRowAsync("B7 too big", "PL38b-huge.jpg", explainContains: "up to 20 MB", button: null);
        await d.ShotAsync("B7-list-too-big");
        await BackToBackupTabAsync("B7 too big");

        // ---- Not accepted ----
        await OpenListAsync("not-accepted", "B7");
        await CheckRowAsync("B7 not accepted", "PL38b-clip.avi", explainContains: "does not keep this kind of file", button: null);
        run.Check(!await d.ExistsAsync("backup-list-all"), "B7. A kind of file the server does not keep has no \"Try again\" (trying again changes nothing)");
        await d.ShotAsync("B7-list-not-accepted");
        await BackToBackupTabAsync("B7 not accepted");

        // ---- Deleted on the server ----
        await OpenListAsync("deleted", "B7");
        await CheckRowAsync("B7 deleted", "PL38b-gone.jpg", explainContains: null, button: "Back up again");
        run.Check(await TextOfAsync("backup-list-all") is { } all && all.Contains("Back up all again", StringComparison.Ordinal), "B7. The list has \"Back up all again\"");
        await d.ShotAsync("B7-list-deleted");

        await d.TapAsync("[data-testid=backup-row-button]");
        run.Check(await d.WaitAsync("confirm-dialog", 10), "B7. \"Back up again\" asks first");
        run.Check(await TextOfAsync("confirm-title") == "Back up this item again?", $"B7. The question: \"{await TextOfAsync("confirm-title")}\"");
        run.Check(await TextOfAsync("confirm-message") is { } message && message.Contains("deleted it forever", StringComparison.Ordinal), "B7. The question says the photo was deleted forever on the server");
        await d.ShotAsync("B7-back-up-again-question");
        await d.BackAsync();
        run.Check(await WaitGoneAsync("confirm-dialog", 10), "B7. The Back key means Cancel: the question is gone");
        run.Check(await d.RelativeAddressAsync() == "backup/deleted" && await d.ExistsAsync("backup-row"), "B7. Cancel changed nothing: still on the list, the photo is still listed");

        await d.TapAsync("[data-testid=backup-row-button]");
        await d.WaitAsync("confirm-dialog", 10);
        await d.TapAsync("[data-testid=confirm-ok]");
        run.Check(await WaitTextAsync("backup-list-message", "will be backed up at the next Backup now", 30), $"B7. The answer: \"{await TextOfAsync("backup-list-message")}\"");
        run.Check(await d.WaitAsync("backup-list-empty", 10), "B7. The photo left the list");
        await d.ShotAsync("B7-after-back-up-again");
        await BackToBackupTabAsync("B7 deleted");
        run.Check(!await d.ExistsAsync("count-deleted-on-the-server"), "B7. The count \"Deleted on the server\" is gone from the Backup tab");
        run.Check(await CountOfAsync("waiting") == 1, $"B7. The photo is waiting for the next backup ({await CountOfAsync("waiting")})");

        await d.TapAsync("[data-testid=backup-start]");
        run.Check(await WaitRunCompleteAsync(300, FinishedOneNotAccepted), "B7. \"Backup now\" sends it (the .avi file is still not accepted, so the headline says so)");
        CheckServerHas("B7", gone);
        run.Check(await CountOfAsync("waiting") == 0, "B7. Nothing is waiting any more");

        await RestartServerAsync([]);
        foreach (var file in new[] { gone, huge, odd })
        {
            await DropAsync(file);
        }

        run.Check(await WaitStartEnabledAsync(90), "B7. The server runs with its normal limit again");
    }

    private async Task OpenListAsync(string kind, string label)
    {
        var d = _d;
        var id = kind switch { "too-big" => "count-too-big", "not-accepted" => "count-not-accepted", _ => "count-deleted-on-the-server" };
        await d.TapAsync($"[data-testid={id}]");
        _run.Check(await d.WaitAsync("backup-list-page", 15) && await d.RelativeAddressAsync() == $"backup/{kind}", $"{label}. A real tap on the count opens its list (backup/{kind})");
        await WaitGoneAsync("backup-list-loading", 30);
        _run.Check(await d.Page.EvaluateAsync<bool>("() => document.querySelector('[data-testid=bottom-bar] [data-testid=tab-backup]')?.getAttribute('aria-current') === 'page'"), $"{label}. The Backup tab stays lit on its list pages");
        _run.Check(await TextOfAsync("backup-list-intro") is { Length: > 20 }, $"{label}. The list explains itself");
    }

    private async Task CheckRowAsync(string label, string name, string? explainContains, string? button)
    {
        var d = _d;
        var rows = await d.Page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('[data-testid=backup-row]')].map(r => r.getAttribute('data-name'))");
        _run.Check(rows.SequenceEqual([name]), $"{label}: the list holds {name} ({string.Join(", ", rows)})");
        var detail = await TextOfAsync("backup-row-detail");
        _run.Check(detail is not null && Regex.IsMatch(detail, @"^\d{1,2} \w{3} \d{4} · \d"), $"{label}: the row shows a date and a size (\"{detail}\")");
        if (explainContains is not null)
        {
            _run.Check(await TextOfAsync("backup-row-explain") is { } explain && explain.Contains(explainContains, StringComparison.Ordinal), $"{label}: the row says why (\"{await TextOfAsync("backup-row-explain")}\")");
        }

        var buttonText = await TextOfAsync("backup-row-button");
        _run.Check(button is null ? buttonText is null : buttonText == button, $"{label}: the row's button is {(button is null ? "not there" : $"\"{button}\"")} ({buttonText ?? "none"})");
        _run.Check(await d.Page.EvaluateAsync<bool>("() => document.querySelectorAll('[data-testid=backup-list] img, [data-testid=backup-list] canvas').length === 0"), $"{label}: no thumbnails");
    }

    private async Task BackToBackupTabAsync(string label)
    {
        await _d.BackAsync();
        _run.Check(await _d.WaitAsync("backup-card", 15) && await _d.RelativeAddressAsync() == "backup", $"{label}: the Back key goes back to the Backup tab");
    }

    private async Task StepB8WifiSettingAsync()
    {
        var run = _run;
        run.Note("---- B8. The Wi-Fi setting ----");
        var d = _d;
        if (!await d.WaitAsync("backup-wifi", 5))
        {
            await d.OpenTabAsync("backup");
        }

        async Task<string> SavedAsync()
        {
            for (var i = 0; i < 8; i++)
            {
                var xml = await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} cat shared_prefs/{PhoneApp.PackageId}_preferences.xml"], _token);
                var m = Regex.Match(xml, "name=\"backup.wifi-only\" value=\"(true|false)\"");
                if (m.Success)
                {
                    return m.Groups[1].Value;
                }

                await Task.Delay(500, _token);
            }

            var last = await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} cat shared_prefs/{PhoneApp.PackageId}_preferences.xml"], _token);
            _run.Note("preferences file names: " + string.Join(", ", Regex.Matches(last, "name=\"([^\"]{1,40})\"").Select(x => x.Groups[1].Value).Where(n => !n.StartsWith("__", StringComparison.Ordinal))));
            return "not saved yet";
        }

        await d.TapAsync("[data-testid=backup-wifi-and-mobile]");
        await Task.Delay(800, _token);
        run.Check(await d.Page.EvaluateAsync<bool>("() => document.querySelector('[data-testid=backup-wifi-and-mobile]').checked"), "B8. A real tap on \"Wi-Fi and mobile data\" chooses it");
        run.Check(await TextOfAsync("backup-wifi-hint") is { } hint && hint.Contains("cost money", StringComparison.Ordinal), "B8. The hint warns about the cost of mobile data");
        run.Check(await SavedAsync() == "false", $"B8. The choice is saved on the phone (backup.wifi-only = {await SavedAsync()})");
        await d.ShotAsync("B8-wifi-and-mobile");

        // It survives the app being closed and started again.
        if (!await OpenBackupTabFreshAsync("B8"))
        {
            return;
        }

        run.Check(await d.Page.EvaluateAsync<bool>("() => document.querySelector('[data-testid=backup-wifi-and-mobile]').checked"), "B8. After the app is started again the choice is still \"Wi-Fi and mobile data\"");

        await d.TapAsync("[data-testid=backup-wifi-only]");
        await Task.Delay(800, _token);
        run.Check(await d.Page.EvaluateAsync<bool>("() => document.querySelector('[data-testid=backup-wifi-only]').checked") && await SavedAsync() == "true", "B8. \"Wi-Fi only\" chosen again and saved (the default)");
        run.Check(await TextOfAsync("backup-wifi-hint") is { } again && again.Contains("Nothing is sent over mobile data", StringComparison.Ordinal), "B8. The hint is the Wi-Fi only one again");
    }

    private async Task StepB9BatteryCardAsync()
    {
        var run = _run;
        run.Note("---- B9. The battery help card appears only after the phone stopped a backup ----");
        var d = _d;
        run.Check(!await d.ExistsAsync("backup-battery-card"), "B9. No battery card while nothing went wrong");

        var big = MakeBigPicture("PL38b-big-3.jpg", 561, BigMegabytes);
        await PushAsync(big);
        if (!await d.WaitAsync("backup-page", 5) && !await OpenBackupTabFreshAsync("B9"))
        {
            return;
        }

        await d.OpenTabAsync("photos");
        await d.OpenTabAsync("backup");
        run.Check(await WaitStartEnabledAsync(), "B9. \"Backup now\" can be tapped");
        _proxy!.MaxBytesPerSecondToServer = 3 * Megabyte;
        await d.TapAsync("[data-testid=backup-start]");
        run.Check(await WaitTextAsync("backup-detail", "PL38b-big-3.jpg", 120), "B9. The big file is being sent");
        await Task.Delay(4000, _token);

        // The phone kills the app (ColorOS does this to apps it thinks use too much battery): the run never ends.
        await d.CloseViewAsync();
        await _adb.RunAsync(["shell", "am", "force-stop", PhoneApp.PackageId], _token);
        _proxy.MaxBytesPerSecondToServer = 0;
        await Task.Delay(1500, _token);
        run.Check(!await ProcessAliveAsync(), "B9. The app was killed in the middle of the backup");

        if (!await OpenBackupTabFreshAsync("B9"))
        {
            return;
        }

        run.Check(await WaitTextAsync("backup-headline", "was stopped before it ended", 60), $"B9. The headline says the last backup was stopped: \"{await TextOfAsync("backup-headline")}\"");
        run.Check(await d.ExistsAsync("backup-battery-card"), "B9. The battery help card is shown");
        // Task 5.3e: the steps are those of this phone's maker.
        var maker = (await _adb.RunAsync(["shell", "getprop", "ro.product.manufacturer"], _token)).Trim();
        var words = maker.ToUpperInvariant() switch { "SAMSUNG" => "Never sleeping apps", "OPPO" or "REALME" or "ONEPLUS" => "Allow background activity", _ => "Unrestricted" };
        run.Check(await TextOfAsync("backup-battery-card") is { } card && card.Contains("Did your phone stop the backup?", StringComparison.Ordinal)
            && card.Contains(words, StringComparison.Ordinal) && card.Contains("Force stop", StringComparison.Ordinal),
            $"B9. It explains what to switch on (the steps for this phone's maker, {maker}: \"{words}\")");
        await d.ShotAsync("B9-battery-card");

        await d.TapAsync("[data-testid=backup-battery-button]");
        var other = "";
        for (var i = 0; i < 12 && (other = await _app.FocusedPackageAsync(_token) ?? "") is "" or PhoneApp.PackageId; i++)
        {
            await Task.Delay(500, _token);
        }

        run.Check(other.Length > 0 && other != PhoneApp.PackageId, $"B9. The button opens an Android page (in front: {other})");
        await _run.SaveFileAsync("B9-battery-android-page.png", await _adb.ScreenshotAsync(_token), _token);
        for (var i = 0; i < 4 && !await BackInTheAppAsync(); i++)
        {
            await _app.PressBackAsync(_token);
            await Task.Delay(700, _token);
        }

        run.Check(await BackInTheAppAsync(), "B9. Back returns to the app");
        await d.ReconnectViewAsync();
        run.Check(await d.WaitAsync("backup-battery-card", 15), "B9. The card is still there (nothing was thrown away)");

        await d.TapAsync("[data-testid=backup-start]");
        run.Check(await WaitRunCompleteAsync(300), "B9. \"Backup now\" goes on where it stopped and ends as complete");
        run.Check(!await d.ExistsAsync("backup-battery-card"), "B9. After a backup that ended well the battery card is gone");
        CheckServerHas("B9", big);
        await AssertNothingHeldAsync("B9 (resumed)");
        await DropAsync(big);
    }

    private async Task StepB10LogOutAndChangeServerAsync()
    {
        var run = _run;
        run.Note("---- B10. Log out and Change server stop a running backup first ----");
        var d = _d;

        // ---- Log out ----
        var bigA = MakeBigPicture("PL38b-big-4.jpg", 571, BigMegabytes);
        await PushAsync(bigA);
        if (!await d.WaitAsync("backup-page", 5) && !await OpenBackupTabFreshAsync("B10"))
        {
            return;
        }

        await d.OpenTabAsync("photos");
        await d.OpenTabAsync("backup");
        run.Check(await WaitStartEnabledAsync(), "B10. \"Backup now\" can be tapped");
        // Slow on purpose: a real tap on an emulator can reach the page 7 s after the check decides to tap, and at 3 MB/s the whole
        // file was sent by then, so the run ended "Complete" and there was nothing left to stop (task 5.2d). At 1 MB/s it takes a minute.
        _proxy!.MaxBytesPerSecondToServer = Megabyte;
        var sentBefore = _proxy.BytesToServer;
        var sinceStart = System.Diagnostics.Stopwatch.StartNew();
        await d.TapAsync("[data-testid=backup-start]");
        run.Check(await WaitTextAsync("backup-detail", "PL38b-big-4.jpg", 120), "B10. A backup is running");
        await Task.Delay(3000, _token);

        run.Check(await d.OpenTabAsync("settings"), "B10. Settings opens while the backup goes on");
        run.Note(string.Create(CultureInfo.InvariantCulture, $"B10. Log out is tapped {sinceStart.Elapsed.TotalSeconds:0.0} s after \"Backup now\": {_proxy.BytesToServer - sentBefore:N0} of {bigA.Size:N0} bytes have gone to the server"));
        await d.TapAsync("[data-testid=logout]");
        run.Check(await d.WaitAsync("server-name", 40), "B10. Log out leads to the Login screen");
        var endedByLogout = await WaitStatusAsync(s => s.IsIdle, TimeSpan.FromSeconds(60));
        run.Check(endedByLogout is { LastKind: "Stopped" }, $"B10. The running backup was stopped by the log out ({endedByLogout?.Last})");
        run.Check(!ServerFingerprints().Contains(bigA.Sha), "B10. The log out cut the upload off in the middle (the server does not have the file yet)");
        await AssertNothingHeldAsync("B10 (log out)");
        await d.ShotAsync("B10-after-logout");

        _proxy.MaxBytesPerSecondToServer = 0;
        await d.LogInAsync();
        run.Check(await d.WaitAsync("tab-photos", 40), "B10. Logging in again opens Photos");
        await d.CloseOtherWindowAsync("login");
        run.Check(await d.OpenTabAsync("backup") && await WaitStartEnabledAsync(90), "B10. The Backup tab is ready again");
        await d.TapAsync("[data-testid=backup-start]");
        run.Check(await WaitRunCompleteAsync(300), "B10. \"Backup now\" goes on after the new login and ends as complete");
        CheckServerHas("B10 log out", bigA);
        await DropAsync(bigA);

        // ---- Change server ----
        var bigB = MakeBigPicture("PL38b-big-5.jpg", 581, BigMegabytes);
        await PushAsync(bigB);
        var copyB = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck38);
        await using var serverB = await CopyServer.StartAsync(_repoRoot, copyB, [], _token);
        var portB = serverB.Address.Port;
        try
        {
            using (var http = new HttpClient { BaseAddress = serverB.Address })
            {
                using var setup = await http.PostAsJsonAsync(
                    "api/v1/setup",
                    new SetupRequest { UserName = "otheradmin", Password = Guid.NewGuid().ToString("N") + "Aa1", ServerName = OtherServerName },
                    _token);
                run.Check(setup.IsSuccessStatusCode, "B10. A second, empty server (\"Other backup PC\") is set up");
            }

            await d.LinkAsync(portB, portB);

            await d.OpenTabAsync("backup");
            run.Check(await WaitStartEnabledAsync(90), "B10. \"Backup now\" can be tapped again");
            _proxy.MaxBytesPerSecondToServer = 1 * Megabyte;
            await d.TapAsync("[data-testid=backup-start]");
            run.Check(await WaitTextAsync("backup-detail", "PL38b-big-5.jpg", 120), "B10. Another backup is running");
            await Task.Delay(3000, _token);

            await d.OpenTabAsync("settings");
            await d.TapAsync("[data-testid=change-server]");
            await d.WaitAsync("connect-title");
            await d.TypeAsync("[data-testid=server-address]", $"127.0.0.1:{portB}");
            await d.TapAsync("[data-testid=connect-button]");
            run.Check(await d.WaitAsync("confirm-title", 30) && await TextOfAsync("confirm-title") == "Connect to a different server?", "B10. Another server on purpose: the app asks \"Connect to a different server?\"");
            run.Check(await _app.ProcessIdAsync(_token) is not null && (await StatusAsync()).Phase != "Idle", "B10. The question does not stop the backup (nothing is decided yet)");
            await d.TapAsync("[data-testid=confirm-ok]");
            if (!await WaitGoneAsync("confirm-title", 4))
            {
                await d.TapAsync("[data-testid=confirm-ok]"); // a phone notification can swallow a tap: a person taps again
            }

            run.Check(await d.WaitAsync("server-name", 40) && string.Equals(await TextOfAsync("server-name"), OtherServerName, StringComparison.OrdinalIgnoreCase), "B10. \"Log out and connect\" leads to the Login screen of the other server");
            var endedByChange = await WaitStatusAsync(s => s.IsIdle, TimeSpan.FromSeconds(60));
            run.Check(endedByChange is { LastKind: "Stopped" }, $"B10. The running backup was stopped before the old login ended ({endedByChange?.Last})");
            await AssertNothingHeldAsync("B10 (change server)");
            await d.ShotAsync("B10-after-change-server");
        }
        finally
        {
            _proxy.MaxBytesPerSecondToServer = 0;
            await d.UnlinkAsync(portB);
        }

        // Back on the first server with a fresh login: the stopped upload goes on from where it was.
        await d.StopAndClearAsync();
        await LogInAsync();
        run.Check(await d.OpenTabAsync("backup") && await WaitStartEnabledAsync(90), "B10. Back on the first server, the Backup tab is ready");
        await d.TapAsync("[data-testid=backup-start]");
        run.Check(await WaitRunCompleteAsync(300), "B10. The backup ends as complete on the first server");
        CheckServerHas("B10 change server", bigB);
        await DropAsync(bigB);
        copyB.Delete();
    }

    // =====================================================================================================================
    // A6: the old WebView
    // =====================================================================================================================

    private async Task StepA6OldWebViewAsync()
    {
        var run = _run;
        run.Note("---- A6. An old Android System WebView: a plain native message instead of the web page ----");
        var d = _d;
        await d.CloseViewAsync();
        await _app.StopAsync(_token);

        // The Debug app reads this file and believes its WebView has that version (Release has no such code: check 3.5 Part C).
        await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c 'echo 70.0.3538.80 > files/webview-pretend.txt'"], _token);
        try
        {
            await _app.StartAsync(_token);
            string xml = "";
            for (var i = 0; i < 20 && !xml.Contains("Update Android System WebView", StringComparison.Ordinal); i++)
            {
                await Task.Delay(1000, _token);
                xml = await DumpAsync();
            }

            await _run.SaveFileAsync("A6-old-webview-screen.png", await _adb.ScreenshotAsync(_token), _token);
            run.Check(xml.Contains("Update Android System WebView", StringComparison.Ordinal), "A6. The screen says \"Update Android System WebView\"");
            run.Check(xml.Contains("too old", StringComparison.Ordinal) && xml.Contains("Play Store", StringComparison.Ordinal), "A6. It says in plain words that the WebView is too old and to update it in the Play Store");
            run.Check(!xml.Contains("android.webkit.WebView", StringComparison.Ordinal), "A6. It is a native screen: no web page is on it");
            var button = BackupServiceProbe.CenterOfNode(xml, "Open the Play Store");
            run.Check(button is not null, "A6. It has the button \"Open the Play Store\"");

            // The title must be below the status bar (the page does not run under it).
            var statusBar = PhoneScreen.StatusBarHeight(await _adb.RunAsync(["shell", "dumpsys", "window"], _token));
            var title = BackupServiceProbe.CenterOfNode(xml, "Update Android System WebView");
            run.Check(statusBar is not null && title is not null && title.Value.Y > statusBar, $"A6. The title is below the status bar (title centre y {title?.Y}, status bar {statusBar} px)");

            if (button is { } at)
            {
                await _adb.RunAsync(["shell", "input", "tap", at.X.ToString(CultureInfo.InvariantCulture), at.Y.ToString(CultureInfo.InvariantCulture)], _token);
                var other = "";
                var problem = false;
                for (var i = 0; i < 12 && !problem && (other = await _app.FocusedPackageAsync(_token) ?? "") is "" or PhoneApp.PackageId; i++)
                {
                    await Task.Delay(500, _token);
                    problem = (await DumpAsync()).Contains("could not be opened", StringComparison.Ordinal);
                }

                run.Check(problem || (other.Length > 0 && other != PhoneApp.PackageId), $"A6. The button opens the Play Store or a browser (in front: {other}), or says in words that it could not");
                await _run.SaveFileAsync("A6-after-button-screen.png", await _adb.ScreenshotAsync(_token), _token);
                for (var i = 0; i < 4 && !await BackInTheAppAsync(); i++)
                {
                    await _app.PressBackAsync(_token);
                    await Task.Delay(800, _token);
                }
            }
        }
        finally
        {
            await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c 'rm -f files/webview-pretend.txt'"], CancellationToken.None);
            await _app.StopAsync(CancellationToken.None);
        }

        // Without the file the very same app starts its pages again.
        await d.StartAppAsync();
        run.Check(await d.WaitAsync("tab-photos", 40), "A6. Without the file the app starts its pages again (the file was the only reason)");
    }
}

public sealed partial class PhoneBackupAccessCheck
{
    /// <summary>
    /// B5a (owner's review of 3.8d, changed after gate 4.9g): right after the app was started, the Backup tab must NEVER say "Log in to your
    /// server first" while logged in, and must not wait for the server to know who is logged in: the name is in the saved login. The server's
    /// answers are held back for 2 seconds (go-between), so an app that asks the server says "Checking…" for at least 2 seconds and fails here.
    /// </summary>
    private async Task StepB5aRightAfterARestartAsync()
    {
        var run = _run;
        var d = _d;
        run.Note("---- B5a. Right after an app start: no waiting \"Checking…\", never \"Log in to your server first\" ----");

        await d.CloseViewAsync();
        await _app.StopAsync(_token);
        _proxy!.ResponseDelayMs = 2000;
        try
        {
            await d.StartAppAsync();
            await d.WaitAsync("tab-photos", 60);
            await d.OpenTabAsync("backup");

            // Writes down every state of the note and of the button from now on.
            await d.Page.EvaluateAsync("""
                () => {
                  window.__plNotes = [];
                  const read = () => {
                    const note = document.querySelector('[data-testid=backup-headline]')?.textContent?.trim() ?? null;
                    const start = document.querySelector('[data-testid=backup-start]');
                    const extra = document.querySelector('[data-testid=backup-start-note]')?.textContent?.trim() ?? null;
                    const state = { note, extra, disabled: start ? start.disabled : null, at: Math.round(performance.now()) };
                    const last = window.__plNotes[window.__plNotes.length - 1];
                    if (!last || last.note !== state.note || last.extra !== state.extra || last.disabled !== state.disabled) { window.__plNotes.push(state); }
                  };
                  read();
                  new MutationObserver(read).observe(document.body, { subtree: true, childList: true, characterData: true, attributes: true });
                }
                """);

            var ready = await d.WaitConditionAsync("(() => { const b = document.querySelector('[data-testid=backup-start]'); return b !== null && !b.disabled; })()", TimeSpan.FromSeconds(60));
            var states = await d.Page.EvaluateAsync<string>("() => JSON.stringify(window.__plNotes)");
            run.Note($"B5a. The states the tab went through: {states}");

            // How long the tab said "Checking…": from each such state to the next one.
            var checkingMs = await d.Page.EvaluateAsync<double>(
                "() => window.__plNotes.reduce((sum, s, i, all) => sum + (s.note === 'Checking…' ? (all[i + 1]?.at ?? performance.now()) - s.at : 0), 0)");
            run.Check(checkingMs < 1000, $"B5a. The tab does not wait for the server to know who is logged in: \"Checking…\" for {checkingMs:0} ms (limit 1,000; the server's answers come 2,000 ms late)");
            run.Check(!states.Contains("Log in to your server first", StringComparison.Ordinal), "B5a. \"Log in to your server first\" is never shown while the person is logged in");
            run.Check(!states.Contains("\"note\":\"Checking…\",\"extra\":null,\"disabled\":false", StringComparison.Ordinal), "B5a. \"Backup now\" is never enabled while the tab says \"Checking…\"");
            run.Check(ready, "B5a. When the server is on, \"Backup now\" is enabled and the note is gone");
            run.Check(await TextOfAsync("backup-start-note") is null, "B5a. No note is left under \"Backup now\"");
            await d.ShotAsync("B5a-after-lookup");
        }
        finally
        {
            _proxy.ResponseDelayMs = 0;
        }
    }
}

public sealed partial class PhoneBackupAccessCheck
{
    /// <summary>
    /// B11 (owner's review of 3.8d): a REAL tap on the backup notification opens the Backup tab. Once while the app runs in the background
    /// (it was on Settings), once on a cold start (the app process was killed, the "Backup ended" notification is still there).
    /// </summary>
    /// <summary>Android's "SERVICE_ADJ": "am kill" ends a process only from this rank up.</summary>
    private const int BackgroundRank = 500;

    private async Task StepB11NotificationOpensTheTabAsync()
    {
        var run = _run;
        var d = _d;
        run.Note("---- B11. A tap on the backup notification opens the Backup tab ----");

        var big = MakeBigPicture("PL38b-big-6.jpg", 601, BigMegabytes);
        await PushAsync(big);
        if (!d.HasPage || !await d.WaitAsync("tab-settings", 5))
        {
            await OpenBackupTabFreshAsync("B11");
        }

        run.Check(await d.OpenTabAsync("settings"), "B11. The app is on the Settings tab");
        await d.OpenTabAsync("backup");
        run.Check(await WaitStartEnabledAsync(90), "B11. \"Backup now\" can be tapped");
        await d.OpenTabAsync("settings");
        _proxy!.MaxBytesPerSecondToServer = Megabyte;
        await StartBackupAsync("B11");
        run.Check(await WaitUploadingAsync(4 * Megabyte) is not null, "B11. A backup is running");

        // ---- 1. The app is open in the background ----
        await _app.PressHomeAsync(_token);
        await Task.Delay(1500, _token);
        // A real finger on a notification card can land while the shade is still moving (it then only closes the shade): one more real tap is
        // allowed, and said out loud. A card that never opens the app fails.
        var onBackup = false;
        for (var tap = 1; tap <= 2 && !onBackup; tap++)
        {
            run.Check(await TapNotificationButtonAsync("Backing up photos"), $"B11. The notification \"Backing up photos\" was found in the shade and tapped with a real finger (tap {tap})");
            await Task.Delay(1500, _token);
            try
            {
                onBackup = await d.WaitConditionAsync("location.pathname === '/backup' && document.querySelector('[data-testid=backup-page]') !== null", TimeSpan.FromSeconds(tap == 1 ? 12 : 20));
            }
            catch (Exception ex) when (ex is Microsoft.Playwright.PlaywrightException or TimeoutException or TaskCanceledException)
            {
                onBackup = false; // the page of an app that is not on the screen does not answer
            }

            if (!onBackup && tap == 1)
            {
                run.Note("B11. The first tap did not bring the app to the front; the phone is put back on the home screen and the card is tapped once more");
                await _app.PressHomeAsync(_token);
                await Task.Delay(1500, _token);
            }
        }

        await d.ShotAsync("B11-opened-by-notification-running");
        run.Check(onBackup, $"B11. The app came to the front on the Backup tab (it was on Settings) ({await d.RelativeAddressAsync()})");
        run.Check(await d.Page.EvaluateAsync<bool>("() => document.querySelector('[data-testid=bottom-bar] [data-testid=tab-backup]')?.getAttribute('aria-current') === 'page'"), "B11. The Backup tab is lit");
        run.Check(await d.ExistsAsync("backup-stop"), "B11. The running backup is shown with its Stop button");

        // ---- 2. A cold start (the process is gone, the notification stays) ----
        await d.TapAsync("[data-testid=backup-stop]");
        await WaitEndedAsync("B11", "Stopped", 60);
        _proxy.MaxBytesPerSecondToServer = 0;
        await d.OpenTabAsync("settings");
        await _app.PressHomeAsync(_token);
        await Task.Delay(1500, _token);
        var pid = await _app.ProcessIdAsync(_token);
        await d.CloseViewAsync();
        // "am kill" ends only a background process and leaves the notifications alone (force-stop would remove them). Android ranks the app
        // as background a few seconds after it left the screen (longer after a backup), and until then it ignores "am kill": wait for the rank.
        var rank = 0;
        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < TimeSpan.FromSeconds(60))
        {
            _ = int.TryParse((await QuietShellAsync($"cat /proc/{pid}/oom_score_adj")).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out rank);
            if (rank >= BackgroundRank)
            {
                break;
            }

            await Task.Delay(500, _token);
        }

        run.Check(rank >= BackgroundRank, $"B11. Android ranks the app as a background process (rank {rank}, after {waited.Elapsed.TotalSeconds:0.0} s more)");
        await _adb.RunAsync(["shell", "am", "kill", PhoneApp.PackageId], _token);
        run.Note($"B11. am kill sent to the app process {pid}");
        await Task.Delay(2500, _token);
        run.Check(await _app.ProcessIdAsync(_token) is null, "B11. The app process is gone (a cold start follows)");
        run.Check(await TapNotificationButtonAsync("Backup ended"), "B11. The notification \"Backup ended\" was found in the shade and tapped with a real finger");
        await Task.Delay(3000, _token);
        await d.ReconnectViewAsync();
        var coldOnBackup = await d.WaitConditionAsync("location.pathname === '/backup' && document.querySelector('[data-testid=backup-page]') !== null", TimeSpan.FromSeconds(60));
        await d.ShotAsync("B11-opened-by-notification-cold-start");
        run.Check(coldOnBackup, $"B11. The cold start opened the Backup tab ({await d.RelativeAddressAsync()})");

        // The tap is one-time: leaving the tab and rotating through other tabs does not bring it back.
        await d.OpenTabAsync("trash");
        await Task.Delay(1500, _token);
        run.Check(await d.RelativeAddressAsync() == "trash", "B11. The tap does not pull the person back to the Backup tab later");

        await DropAsync(big);
    }
}
