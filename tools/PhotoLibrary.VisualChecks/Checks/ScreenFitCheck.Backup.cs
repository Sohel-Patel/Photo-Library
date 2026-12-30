using System.Globalization;
using System.Net.Http.Json;
using ImageMagick;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.8e: the screens of the Backup tab in check 3.R. Every pretend phone measures the tab, its setup page ("Permissions"), the three list
/// pages (Deleted on the server, Not accepted, Too big) and the question "Back up this item again?". The first pretend phone of a device also
/// measures the state with NOTHING allowed (the "Set up backup" card and the setup page with its buttons), then allows everything (the real
/// Android questions on a real phone, <c>pm grant</c> on the emulator) and puts two made-up items into the phone's own list: one picture that was
/// deleted forever on the server and one file of a kind the server does not keep. Both are real rows of the real list. Afterwards the app is
/// installed new (no permission, no list) and the test files are deleted from the phone.
/// </summary>
public sealed partial class ScreenFitCheck
{
    private const string BackupPhoneFolder = "/sdcard/DCIM/PL-check-3-R";
    private bool _backupTouched;
    private bool _backupSeeded;
    private bool _backupSeedFailed;
    private string _backupTemp = "";

    private Task<bool> WaitBackupTabAsync() =>
        _d.WaitConditionAsync(
            "(() => { const h = document.querySelector('[data-testid=backup-headline]'); return h !== null && h.textContent.trim().length > 0 && !h.textContent.includes('Checking'); })()",
            TimeSpan.FromSeconds(30));

    private async Task BackupScreensAsync(bool full)
    {
        if (!_backupSeeded && !_backupSeedFailed)
        {
            await BackupFirstTimeAsync();
        }

        await ShowNewChoiceNoteAgainAsync();
        if (!await ReachAsync("backup-tab", async () => await _d.OpenTabAsync("backup") && await WaitBackupTabAsync()))
        {
            return;
        }

        await Task.Delay(800, _token); // the counts are read when the tab opens
        await MeasureWithEndAsync("backup-tab");
        await ChoiceScreensAsync();

        // The setup page, from the quiet "Permissions" button (everything is allowed now).
        await ReachAsync("backup-setup", async () =>
        {
            await _d.TapAsync("[data-testid=backup-permissions-link]");
            return await _d.WaitAsync("setup-title", 15);
        });
        await MeasureWithEndAsync("backup-setup");
        await ReachAsync("backup-tab-again", async () => await _d.OpenTabAsync("backup") && await WaitBackupTabAsync());

        if (!full)
        {
            return;
        }

        foreach (var (kind, countId) in new[] { ("deleted", "count-deleted-on-the-server"), ("not-accepted", "count-not-accepted"), ("too-big", "count-too-big") })
        {
            if (!await ReachAsync($"backup-list-{kind}", () => OpenBackupListAsync(kind, countId)))
            {
                continue;
            }

            await MeasureWithEndAsync($"backup-list-{kind}");
            if (kind == "deleted" && await _d.ExistsAsync("backup-row-button"))
            {
                await ReachAsync("question-back-up-again", async () =>
                {
                    await _d.TapAsync("[data-testid=backup-row-button]");
                    return await _d.WaitAsync("confirm-dialog", 10);
                });
                await MeasureAsync("question-back-up-again");
                await CancelQuestionAsync("question-back-up-again-cancel");
            }

            await ReachAsync("backup-tab-after-list", async () =>
            {
                await _d.BackAsync();
                return await _d.WaitAsync("backup-card", 15);
            });
        }
    }

    /// <summary>A list page: a real tap on its count when the Backup tab shows one; a list with nothing in it has no count, so its page is opened by its address.</summary>
    private async Task<bool> OpenBackupListAsync(string kind, string countId)
    {
        if (await _d.ExistsAsync(countId))
        {
            await _d.TapAsync($"[data-testid={countId}]");
        }
        else
        {
            await _d.Page.EvaluateAsync($"() => window.Blazor.navigateTo('backup/{kind}')");
        }

        return await _d.WaitAsync("backup-list-page", 15)
            && await _d.WaitConditionAsync("document.querySelector('[data-testid=backup-list-loading]') === null", TimeSpan.FromSeconds(20));
    }

    // =====================================================================================================================
    // "What to back up" (task 5.2d)
    // =====================================================================================================================

    // A phone that updated sees a note once. The Debug app is installed new here, so the note is switched on by a Debug command.
    private async Task ShowNewChoiceNoteAgainAsync()
    {
        await _d.OpenTabAsync("photos");
        await _adb.RunAsync(["shell", "am broadcast -n com.suhel.photos/com.suhel.photos.DebugBackupReceiver --es command 'choice-note' --ei id 1"], _token);
        await Task.Delay(800, _token);
    }

    /// <summary>Taps the other choice, measures its question and says yes. Then waits until the phone has been checked.</summary>
    private async Task ChooseAsync(string choice, string question)
    {
        if (!await ReachAsync(question, async () =>
            {
                await _d.TapAsync($"[data-testid=backup-choice-{choice}]");
                return await _d.WaitAsync("confirm-dialog", 15);
            }))
        {
            return;
        }

        await MeasureAsync(question);
        await _d.TapAsync("[data-testid=confirm-ok]");
        await Task.Delay(1500, _token);
        await WaitBackupTabAsync();
    }

    // The card with "Camera only" (on a phone with no camera photos: with the warning), both questions, and back to "Everything".
    private async Task ChoiceScreensAsync()
    {
        if (!_backupSeeded || !await _d.ExistsAsync("backup-choice"))
        {
            return;
        }

        // Every pretend phone gets the login's saved settings back, and on a new install they hold "Camera only". A tap on the choice
        // that is already chosen asks nothing, so "Everything" is chosen first.
        if (await _d.Page.EvaluateAsync<bool>("() => document.querySelector('[data-testid=backup-choice-camera]')?.checked === true"))
        {
            await ChooseAsync("everything", "question-back-up-everything");
        }

        await ChooseAsync("camera", "question-camera-only");
        await _d.Page.EvaluateAsync("() => window.scrollTo(0, 0)"); // the warning card at the top is in the picture
        var warning = await _d.Page.EvaluateAsync<bool>("() => document.querySelector('[data-testid=backup-card]')?.getAttribute('data-no-camera-photos') === 'true'");
        _run.Note(warning
            ? "3.R backup: \"Camera only\" shows the warning \"No camera photos found\""
            : "3.R backup: the phone has photos in its camera folder, so the warning \"No camera photos found\" is not on this measurement");
        await MeasureWithEndAsync("backup-tab-camera-only");
        await ChooseAsync("everything", "question-back-up-everything");
    }

    // =====================================================================================================================
    // the first pretend phone of a device: nothing allowed, then everything allowed and two real rows in the lists
    // =====================================================================================================================

    private async Task BackupFirstTimeAsync()
    {
        var run = _run;
        _backupTouched = true;
        _backupTemp = Directory.CreateTempSubdirectory("pl3r-backup-").FullName;
        try
        {
            // 1. Nothing is allowed yet (the app was just installed): the Backup tab's card and the page with its buttons.
            if (await ReachAsync("backup-tab-setup", async () => await _d.OpenTabAsync("backup") && await _d.WaitAsync("backup-setup-card", 25)))
            {
                await MeasureWithEndAsync("backup-tab-setup");
                await ReachAsync("backup-setup-needed", async () =>
                {
                    await _d.TapAsync("[data-testid=backup-setup-button]");
                    return await _d.WaitAsync("setup-title", 15);
                });
                var needed = await SetupScreenProbe.ReadAsync(_d.Page);
                run.Check(!needed.ChoiceShown, "3.R backup: while a permission is missing, \"Set up backup\" has no card \"What to back up\"");
                if (_profileName == "P0")
                {
                    run.Check(needed.FirstButtonInView, "3.R backup: at the normal text size (P0) the first permission button is on the screen without scrolling");
                }
                else
                {
                    run.Note($"3.R backup: on {_profileName} the first permission button is {(needed.FirstButtonInView ? "" : "NOT ")}on the screen without scrolling (not judged)");
                }

                await MeasureWithEndAsync("backup-setup-needed");
            }

            // 2. Allow everything.
            if (!await AllowEverythingAsync())
            {
                _backupSeedFailed = true;
                run.Note("3.R backup: the permissions could not be given; the lists are measured empty");
                return;
            }

            // Before the first backup "Set up backup" also offers the choice (task 5.2d).
            await ReachAsync("backup-setup-choice", async () =>
            {
                await _d.OpenTabAsync("photos");
                await _d.OpenTabAsync("backup");
                if (!await _d.WaitAsync("backup-permissions-link", 25))
                {
                    return false;
                }

                await _d.TapAsync("[data-testid=backup-permissions-link]");
                return await _d.WaitAsync("backup-choice", 25);
            });
            await Task.Delay(800, _token); // the page scrolls to the card after it is drawn
            var offered = await SetupScreenProbe.ReadAsync(_d.Page);
            run.Check(offered is { ChoiceShown: true, ChoiceInView: true },
                $"3.R backup: everything is allowed: the card \"What to back up\" is on the screen without scrolling (shown {offered.ChoiceShown}, in view {offered.ChoiceInView})");
            await MeasureWithEndAsync("backup-setup-choice");

            // 3. Two real rows: a picture deleted forever on the server, and a file of a kind the server does not keep.
            var gone = MakeBackupPicture("PL3R-gone.jpg", 41);
            var clipSource = MakeBackupPicture("PL3R-clip-source.jpg", 42);
            var clip = Path.Combine(_backupTemp, "PL3R-clip.avi");
            File.Copy(clipSource, clip, overwrite: true);

            using (var http = new HttpClient { BaseAddress = _library!.Server.Address })
            {
                var api = await DevApi.LoginAsync(http, _credentials, _token);
                await TusUpload.UploadAsync(http, gone, new DateTime(2020, 6, 1, 12, 0, 0, DateTimeKind.Utc), _token);
                Guid? id = null;
                foreach (var month in await api.GetMonthsAsync(_token))
                {
                    id ??= (await api.GetMonthAsync(month, _token)).FirstOrDefault(a => a.OriginalFileName == "PL3R-gone.jpg")?.Id;
                }

                if (id is null)
                {
                    throw new VisualCheckException("The library server has no PL3R-gone.jpg after the upload.");
                }

                await api.MoveToTrashAsync(id.Value, _token);
                using var purge = await http.DeleteAsync($"api/v1/trash/{id.Value:D}", _token);
                run.Check(purge.IsSuccessStatusCode, $"3.R backup: the made-up picture was deleted forever on the library server ({(int)purge.StatusCode})");
            }

            await _adb.RunAsync(["shell", $"mkdir -p {BackupPhoneFolder}"], _token);
            foreach (var file in new[] { gone, clip })
            {
                await _adb.RunAsync(["push", file, $"{BackupPhoneFolder}/{Path.GetFileName(file)}"], _token);
                await _adb.RunAsync(["shell", "am", "broadcast", "-a", "android.intent.action.MEDIA_SCANNER_SCAN_FILE", "-d", $"file://{BackupPhoneFolder}/{Path.GetFileName(file)}"], _token);
            }

            await Task.Delay(3000, _token);

            // 4. One real backup with a real tap.
            await _d.OpenTabAsync("backup");
            await _d.OpenTabAsync("photos");
            await _d.OpenTabAsync("backup");
            // A new install backs up "Camera only" and these two files are not in the camera folder: choose "Everything" (with its question).
            // An app installed over an older one already has "Everything", and then there is nothing to choose.
            var everythingAlready = await _d.WaitAsync("backup-choice", 30)
                && await _d.Page.EvaluateAsync<bool>("() => document.querySelector('[data-testid=backup-choice-everything]')?.checked === true");
            if (!everythingAlready)
            {
                await ChooseAsync("everything", "question-back-up-everything");
            }

            var ready = await _d.WaitConditionAsync("(() => { const b = document.querySelector('[data-testid=backup-start]'); return b !== null && !b.disabled; })()", TimeSpan.FromSeconds(60));
            if (!ready)
            {
                _backupSeedFailed = true;
                run.Note("3.R backup: \"Backup now\" could not be tapped; the lists are measured empty");
                return;
            }

            await _d.TapAsync("[data-testid=backup-start]");
            await _d.WaitAsync("backup-stop", 20);
            var done = await _d.WaitConditionAsync(
                "document.querySelector('[data-testid=backup-stop]') === null && (document.querySelector('[data-testid=backup-headline]')?.textContent ?? '').includes('could not be backed up')",
                TimeSpan.FromSeconds(120));
            await Task.Delay(1500, _token);
            var deleted = await _d.Page.EvaluateAsync<string?>("() => document.querySelector('[data-testid=count-deleted-on-the-server]')?.getAttribute('data-count') ?? null");
            var notAccepted = await _d.Page.EvaluateAsync<string?>("() => document.querySelector('[data-testid=count-not-accepted]')?.getAttribute('data-count') ?? null");
            _backupSeeded = done && deleted == "1" && notAccepted == "1";
            run.Check(_backupSeeded, $"3.R backup: the phone's own lists hold a real row each (backup complete {done}; deleted on the server {deleted ?? "none"}; not accepted {notAccepted ?? "none"})");
            _backupSeedFailed = !_backupSeeded;
        }
        catch (Exception ex) when (ex is VisualCheckException or Microsoft.Playwright.PlaywrightException or TimeoutException or IOException or HttpRequestException)
        {
            _backupSeedFailed = true;
            run.Note($"3.R backup: the lists could not be filled ({ex.Message.Split('\n')[0]}); they are measured as they are");
        }
    }

    private string MakeBackupPicture(string name, int seed)
    {
        var path = Path.Combine(_backupTemp, name);
        using var image = new MagickImage(MagickColor.FromRgb((byte)(seed * 5), (byte)(seed * 3), (byte)(255 - seed * 2)), 96, 64);
        image.Format = MagickFormat.Jpeg;
        image.Write(path);
        return path;
    }

    /// <summary>
    /// Gives every permission the Backup tab asks for: on the emulator with <c>pm grant</c> (and a new start of the app with the saved login), on a
    /// real phone with Android's own questions (found with <c>uiautomator dump</c>, answered with real taps).
    /// </summary>
    private async Task<bool> AllowEverythingAsync()
    {
        if (_isEmulator)
        {
            var api = await _app.ApiLevelAsync(_token);
            string[] grants = api >= 33
                ? ["READ_MEDIA_IMAGES", "READ_MEDIA_VIDEO", "ACCESS_MEDIA_LOCATION", "POST_NOTIFICATIONS", .. api >= 34 ? new[] { "READ_MEDIA_VISUAL_USER_SELECTED" } : []]
                : ["READ_EXTERNAL_STORAGE", "ACCESS_MEDIA_LOCATION"];
            foreach (var permission in grants)
            {
                await _adb.RunAsync(["shell", "pm", "grant", PhoneApp.PackageId, $"android.permission.{permission}"], _token);
            }

            await _d.CloseViewAsync();
            await StartLoggedInAsync();
            return await _d.WaitAsync("tab-photos", 40);
        }

        if (!await _d.OpenTabAsync("backup"))
        {
            return false;
        }

        if (await _d.ExistsAsync("backup-setup-button"))
        {
            await _d.TapAsync("[data-testid=backup-setup-button]");
            await _d.WaitAsync("setup-title", 15);
        }
        else if (await _d.ExistsAsync("backup-permissions-link"))
        {
            await _d.TapAsync("[data-testid=backup-permissions-link]");
            await _d.WaitAsync("setup-title", 15);
        }

        for (var round = 0; round < 6; round++)
        {
            if (await _d.Page.EvaluateAsync<bool>("() => document.querySelector('[data-testid=setup-headline]')?.getAttribute('data-ready') === 'true'"))
            {
                break;
            }

            foreach (var key in new[] { "photos", "location", "notifications" })
            {
                if (await _d.ExistsAsync($"setup-button-{key}"))
                {
                    await _d.TapAsync($"[data-testid=setup-button-{key}]");
                    await AnswerPermissionQuestionAsync();
                    await Task.Delay(1000, _token);
                    break; // the page changed: read it again
                }
            }
        }

        var ready = await _d.Page.EvaluateAsync<bool>("() => document.querySelector('[data-testid=setup-headline]')?.getAttribute('data-ready') === 'true'");
        if (ready)
        {
            await MeasureAsync("backup-setup-allowed");
        }

        return ready;
    }

    /// <summary>Waits a few seconds for Android's own permission question and taps "Allow all" or "Allow" with a real finger. Android may allow silently: then nothing comes.</summary>
    private async Task AnswerPermissionQuestionAsync()
    {
        var stop = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < stop)
        {
            string xml;
            try
            {
                xml = await _adb.RunAsync(["exec-out", "uiautomator", "dump", "/dev/tty"], _token);
            }
            catch (VisualCheckException)
            {
                await Task.Delay(600, _token);
                continue;
            }

            if (PermissionDialog.IsShown(xml))
            {
                var button = PermissionDialog.Find(xml, PermissionButton.AllowAll) ?? PermissionDialog.Find(xml, PermissionButton.Allow);
                if (button is not null)
                {
                    var (x, y) = button.Middle;
                    await _adb.RunAsync(["shell", "input", "tap", x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture)], _token);
                    await Task.Delay(1500, _token);
                    return;
                }
            }

            await Task.Delay(600, _token);
        }
    }

    /// <summary>The test files go, and so do their rows in Android's photo list; the app is installed new (no permission, no list of the phone's own).</summary>
    private async Task CleanUpBackupAsync(CancellationToken cleanup)
    {
        var run = _run;
        try
        {
            await _app.StopAsync(cleanup);
            var listing = await _adb.RunAsync(["shell", $"ls {BackupPhoneFolder} 2>/dev/null; true"], cleanup);
            var names = listing.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            await _adb.RunAsync(["shell", $"rm -rf {BackupPhoneFolder}"], cleanup);
            foreach (var name in names)
            {
                await _adb.RunAsync(["shell", "am", "broadcast", "-a", "android.intent.action.MEDIA_SCANNER_SCAN_FILE", "-d", $"file://{BackupPhoneFolder}/{name}"], cleanup);
            }

            var left = await _adb.RunAsync(["shell", $"ls {BackupPhoneFolder} 2>/dev/null; true"], cleanup);
            run.Check(string.IsNullOrWhiteSpace(left), "The backup test files are deleted from the phone");

            await _app.UninstallIfInstalledAsync(cleanup);
            var (installed, tail) = await PhoneApp.InstallAsync(_repoRoot, _adb, cleanup);
            run.Check(installed, "The app is installed again, new: no permission is given and the phone's own backup list is gone");
            if (!installed)
            {
                run.Note(tail);
            }
        }
        catch (Exception ex) when (ex is VisualCheckException or IOException or OperationCanceledException)
        {
            run.Check(false, $"The backup test files or the app could not be put back: {ex.Message.Split('\n')[0]}");
        }

        try
        {
            if (_backupTemp.Length > 0)
            {
                Directory.Delete(_backupTemp, recursive: true);
            }
        }
        catch (IOException)
        {
            run.Note($"could not delete {_backupTemp}");
        }
    }
}
