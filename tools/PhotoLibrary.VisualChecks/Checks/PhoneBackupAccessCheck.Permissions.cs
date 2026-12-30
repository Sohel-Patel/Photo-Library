using System.Globalization;
using System.Text.Json;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>One line of the "Set up backup" screen as the page shows it.</summary>
public sealed record SetupRowView(string Key, bool Ok, string State, string Explain, string? Button, string? Action);

/// <summary>The "Set up backup" screen at one moment (read through the WebView's debug link; read-only).</summary>
public sealed record SetupView(bool Ready, string Headline, IReadOnlyList<SetupRowView> Rows)
{
    public SetupRowView Row(string key) => Rows.Single(r => r.Key == key);

    public override string ToString() =>
        $"ready={Ready}; " + string.Join("; ", Rows.Select(r => $"{r.Key}: {r.State}{(r.Button is null ? "" : $" [{r.Button}]")}"));
}

public sealed partial class PhoneBackupAccessCheck
{
    private const string ReadSetupScript = """
        () => {
          const q = id => document.querySelector(`[data-testid=${id}]`);
          const t = id => { const e = q(id); return e ? e.textContent.trim() : ''; };
          const head = q('setup-headline');
          return {
            ready: !!head && head.dataset.ready === 'true',
            headline: t('setup-headline'),
            rows: ['photos', 'location', 'notifications'].map(key => {
              const row = q('setup-row-' + key), button = q('setup-button-' + key);
              return { key, ok: !!row && row.dataset.ok === 'true', state: t('setup-state-' + key), explain: t('setup-explain-' + key),
                       button: button ? button.textContent.trim() : null, action: button ? button.dataset.action : null };
            })
          };
        }
        """;

    private async Task<SetupView> ReadSetupAsync()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var root = await _d.Page.EvaluateAsync<JsonElement>(ReadSetupScript);
                static string S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                var rows = root.GetProperty("rows").EnumerateArray()
                    .Select(r => new SetupRowView(
                        S(r, "key"),
                        r.GetProperty("ok").GetBoolean(),
                        S(r, "state"),
                        S(r, "explain"),
                        r.TryGetProperty("button", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() : null,
                        r.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null))
                    .ToList();
                return new SetupView(root.GetProperty("ready").GetBoolean(), S(root, "headline"), rows);
            }
            catch (Exception ex) when (ex is Microsoft.Playwright.PlaywrightException && attempt < 4)
            {
                await Task.Delay(500, _token); // a draw is going on: read again
            }
        }
    }

    /// <summary>Waits until the screen satisfies the condition (reads it every 0.6 s); null when the time is up.</summary>
    private async Task<SetupView?> WaitSetupAsync(Func<SetupView, bool> condition, TimeSpan? timeout = null)
    {
        var stop = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(15));
        while (true)
        {
            var view = await ReadSetupAsync();
            if (condition(view))
            {
                return view;
            }

            if (DateTime.UtcNow > stop)
            {
                return null;
            }

            await Task.Delay(600, _token);
        }
    }

    /// <summary>Backup tab, then the "Set up backup" button of its card, with real taps (task 3.8d). The address must then be <c>backup-setup</c>.</summary>
    private async Task OpenSetupScreenAsync()
    {
        var d = _d;
        if (!await d.OpenTabAsync("backup"))
        {
            throw new VisualCheckException("The Backup tab did not open.");
        }

        // The card is there while a permission is missing; with everything allowed a quiet "Permissions" button takes its place.
        await d.TapAsync(await d.ExistsAsync("backup-setup-button") ? "[data-testid=backup-setup-button]" : "[data-testid=backup-permissions-link]");
        if (!await d.WaitAsync("setup-title"))
        {
            throw new VisualCheckException("The Set up backup screen did not open from the Backup tab.");
        }
    }

    // =====================================================================================================================
    // Android's own question
    // =====================================================================================================================

    private async Task<string> DumpAsync()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await _adb.RunAsync(["exec-out", "uiautomator", "dump", "/dev/tty"], _token);
            }
            catch (VisualCheckException) when (attempt < 3)
            {
                await Task.Delay(800, _token); // "could not get idle state": the screen is changing, try again
            }
        }
    }

    private int _dialogCount;

    /// <summary>
    /// Waits for Android's permission question, saves a picture of the whole screen, and taps the first of <paramref name="wanted"/> that the
    /// question offers (a real finger tap). Says which button it pressed. Throws when no question comes in 25 s or none of the buttons is on it.
    /// </summary>
    private async Task<PermissionButton> AnswerDialogAsync(string shot, params PermissionButton[] wanted) => (await AnswerDialogAsync(shot, 25, wanted))!.Value;

    /// <summary>The same, waiting <paramref name="waitSeconds"/> only; null when no question came (Android sometimes allows silently: a group that is allowed already).</summary>
    private async Task<PermissionButton?> AnswerDialogAsync(string shot, int waitSeconds, params PermissionButton[] wanted)
    {
        string xml = "";
        var stop = DateTime.UtcNow.AddSeconds(waitSeconds);
        while (DateTime.UtcNow < stop)
        {
            xml = await DumpAsync();
            if (PermissionDialog.IsShown(xml))
            {
                break;
            }

            await Task.Delay(700, _token);
        }

        if (!PermissionDialog.IsShown(xml))
        {
            await _run.SaveFileAsync($"{shot}-no-dialog-screen.png", await _adb.ScreenshotAsync(_token), _token);
            if (waitSeconds < 25)
            {
                return null;
            }

            throw new VisualCheckException($"No permission question appeared in {waitSeconds} s. On the screen: {PermissionDialog.Describe(xml)}");
        }

        _dialogCount++;
        await _run.SaveFileAsync($"{shot}-dialog-screen.png", await _adb.ScreenshotAsync(_token), _token);
        _run.Note($"Android's question is on the screen (from {PermissionDialog.PackageOf(xml)}); buttons: {PermissionDialog.Describe(xml)}");
        foreach (var button in wanted)
        {
            if (PermissionDialog.Find(xml, button) is { } node)
            {
                var (x, y) = node.Middle;
                await _adb.RunAsync(["shell", "input", "tap", x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture)], _token);
                _run.Note($"tapped \"{node.Text}\" ({button}) at {x},{y}");
                await Task.Delay(1500, _token);
                return button;
            }
        }

        throw new VisualCheckException($"The question has none of the buttons {string.Join(" / ", wanted)}. It has: {PermissionDialog.Describe(xml)}");
    }

    /// <summary>The page is on the screen again after a question (a window of another app in front is a failure).</summary>
    private async Task<bool> BackInTheAppAsync()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (await _app.FocusedPackageAsync(_token) == PhoneApp.PackageId)
            {
                return true;
            }

            await Task.Delay(500, _token);
        }

        return false;
    }

    // =====================================================================================================================
    // A1: the screen with nothing allowed
    // =====================================================================================================================

    private async Task StepA1NothingAllowedAsync()
    {
        var run = _run;
        var d = _d;
        run.Note("---- A1. Set up backup, nothing allowed yet ----");
        await OpenSetupScreenAsync();
        run.Check(await d.RelativeAddressAsync() == "backup-setup", "A1. The Backup tab's \"Set up backup\" card opens the Set up backup screen (the address is backup-setup)");
        await d.ShotAsync("A1-setup-nothing");

        var view = await ReadSetupAsync();
        run.Note($"A1. {view}");
        run.Check(!view.Ready, "A1. Nothing is allowed, so backup is not ready");
        run.Check(view.Row("photos").State == "Not allowed" && view.Row("photos").Button == "Allow photos and videos", "A1. Photos and videos: \"Not allowed\", button \"Allow photos and videos\"");
        if (_api >= 34)
        {
            run.Check(view.Row("location").State == "Not allowed" && view.Row("location").Button is null && view.Row("location").Explain.Contains("Allow all photos and videos first", StringComparison.Ordinal), "A1. Location in photos: \"Not allowed\", no button, it says to allow all photos first (Android 14+ shows no place question before that)");
        }
        else
        {
            run.Check(view.Row("location").State == "Not allowed" && view.Row("location").Button == "Allow photo location", "A1. Location in photos: \"Not allowed\", button \"Allow photo location\"");
        }

        run.Check(_api >= 34 || view.Row("location").Explain.Contains("Android removes the place", StringComparison.Ordinal), "A1. The location row says why it matters (Android removes the place from every photo)");
        run.Check(await d.ExistsAsync("setup-intro"), "A1. The screen explains what backup does");
        var sight = await SetupScreenProbe.ReadAsync(d.Page);
        run.Check(!sight.ChoiceShown, "A1. A permission is missing: no card \"What to back up\"");
        run.Check(sight.FirstButtonInView, "A1. The first permission button is on the screen without scrolling");
        run.Check(await d.Page.EvaluateAsync<bool>("() => !document.querySelector('.error-box') && !document.querySelector('[role=alert]')"), "A1. No red error box (a missing permission is a thing to do, not an error)");

        // Back goes back to the Backup tab.
        await d.BackAsync();
        run.Check(await d.WaitAsync("backup-page") && await d.RelativeAddressAsync() == "backup", "A1. Back goes back to the Backup tab");
        await OpenSetupScreenAsync();
    }

    // =====================================================================================================================
    // A2: the location is refused until Android stops asking
    // =====================================================================================================================

    private async Task StepA2RefusalAsync()
    {
        var run = _run;
        var d = _d;
        run.Note("---- A2. Refusing the photo location until Android stops asking ----");
        _dialogCount = 0;
        if (_api >= 34)
        {
            // Android 14+ shows no question for the place while the photos are not allowed (the screen has no button then).
            // So the person first picks SOME photos; the place is asked after that.
            await PushTestFilesAsync();
            await d.TapAsync("[data-testid=setup-button-photos]");
            var chosen = await AnswerDialogAsync("A2-photos-select", PermissionButton.SelectPhotos, PermissionButton.Allow);
            if (chosen == PermissionButton.SelectPhotos)
            {
                await PickInTheSystemPickerAsync();
            }

            await BackInTheAppAsync();
            var some = await WaitSetupAsync(v => v.Row("photos").State != "Not allowed", TimeSpan.FromSeconds(15));
            run.Note($"A2. photos picked first: {some}");
            run.Check(some?.Row("photos").State == "Only some photos allowed", "A2. \"Select photos and videos\" is read as \"Only some photos allowed\"");
            run.Check(some is { Ready: false } && some.Row("photos").Button == "Allow all" && some.Row("photos").Explain.Contains("needs \"Allow all\"", StringComparison.Ordinal),
                "A2. Backup is not ready, the row says it needs \"Allow all\", and offers the button \"Allow all\"");
            run.Check(some is not null && some.Row("location").Button is null && some.Row("location").Explain.Contains("Allow all photos and videos first", StringComparison.Ordinal),
                "A2. With only some photos the location row has no button (Android shows no place question then) and says to allow all first");
            await d.ShotAsync("A2-only-some");
            run.Check(!(await SetupScreenProbe.ReadAsync(d.Page)).ChoiceShown, "A2. With only some photos allowed there is no card \"What to back up\"");
            await d.TapAsync("[data-testid=setup-button-photos]");
            await AnswerDialogAsync("A2-photos-all", PermissionButton.AllowAll, PermissionButton.Allow);
            await BackInTheAppAsync();
            var all = await WaitSetupAsync(v => v.Row("photos").Ok, TimeSpan.FromSeconds(15));
            run.Check(all is not null, "A2. \"Allow all\" makes the photos \"Allowed\"");
            run.Check(all?.Row("location").Button == "Allow photo location", "A2. Now the location row offers its own question");
        }

        SetupView? view = null;
        var silent = false;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await d.TapAsync("[data-testid=setup-button-location]");
            var answered = await AnswerDialogAsync($"A2-refuse-{attempt}", 8, PermissionButton.Deny);
            if (answered is null)
            {
                // Android allows the place without a question when all photos are allowed already (seen on Android 16 and on the Oppo).
                silent = (await WaitSetupAsync(v => v.Row("location").Ok, TimeSpan.FromSeconds(10))) is not null;
                run.Note(silent
                    ? "A2. Android allowed the photo location without a question (all photos are allowed): there is nothing to refuse on this phone"
                    : "A2. No question and the location is still not allowed");
                run.Check(silent, "A2. Without a question, the location was allowed (not left in a dead end)");
                break;
            }

            run.Check(await BackInTheAppAsync(), $"A2. After \"Don't allow\" ({attempt}) the app is in front again");
            view = await WaitSetupAsync(v => v.Row("location").Action is not null, TimeSpan.FromSeconds(8));
            run.Note($"A2. after refusal {attempt}: {view}");
            if (view?.Row("location").Action == "OpenSettings")
            {
                break;
            }
        }
        if (silent)
        {
            return;
        }

        run.Check(view?.Row("location").State == "Not allowed", "A2. The location is still \"Not allowed\" after the refusals");
        run.Check(view?.Row("location").Action == "OpenSettings" && view.Row("location").Button == "Open settings", $"A2. Once Android no longer asks, the button is \"Open settings\" (Android showed its question {_dialogCount} time(s))");
        run.Check(view?.Row("location").Explain.Contains("will not ask again", StringComparison.Ordinal) == true, "A2. The row says Android will not ask again, and where to allow it");
        await d.ShotAsync("A2-open-settings");

        // "Open settings" opens the app's page in the Settings app.
        await d.TapAsync("[data-testid=setup-button-location]");
        var other = "";
        for (var i = 0; i < 20 && (other = await _app.FocusedPackageAsync(_token) ?? "") is "" or PhoneApp.PackageId; i++)
        {
            await Task.Delay(500, _token);
        }

        run.Check(other.Length > 0 && other != PhoneApp.PackageId, $"A2. \"Open settings\" opens the Settings app (in front: {other})");
        await _run.SaveFileAsync("A2-settings-app-screen.png", await _adb.ScreenshotAsync(_token), _token);
        await _app.PressBackAsync(_token);
        await Task.Delay(1200, _token);
        if (!await BackInTheAppAsync())
        {
            await _app.OpenFromLauncherAsync(_token);
            await Task.Delay(1500, _token);
        }

        run.Check(await BackInTheAppAsync(), "A2. Back from the Settings app returns to the app");
        var after = await WaitSetupAsync(v => v.Row("location").State == "Not allowed", TimeSpan.FromSeconds(8));
        run.Check(after?.Row("location").Action == "OpenSettings", "A2. The screen is read again: nothing changed, so it still offers \"Open settings\"");
    }

    // =====================================================================================================================
    // A3: allow everything
    // =====================================================================================================================

    private async Task StepA3AllowAsync()
    {
        var run = _run;
        var d = _d;
        run.Note("---- A3. Allowing everything ----");
        if (_isEmulator && _api >= 34)
        {
            await PushTestFilesAsync(); // so the system photo picker has pictures to offer
        }

        await OpenSetupScreenAsync();

        // Photos and videos. Android 14+: step A2 already allowed all of them (after picking some first).
        if (!(await ReadSetupAsync()).Row("photos").Ok)
        {
            await d.TapAsync("[data-testid=setup-button-photos]");
            await AnswerDialogAsync("A3-photos", PermissionButton.AllowAll, PermissionButton.Allow);
        }

        await BackInTheAppAsync();
        var photos = await WaitSetupAsync(v => v.Row("photos").Ok, TimeSpan.FromSeconds(15));
        run.Check(photos is not null, $"A3. Photos and videos: \"Allowed\" ({photos?.Row("photos").State ?? "still " + (await ReadSetupAsync()).Row("photos").State})");

        // The place in photos. On some Android versions (the Oppo, API 33) it is in the same group as the photos
        // and comes with them: then there is nothing to ask.
        var afterPhotos = await WaitSetupAsync(v => v.Row("location").Ok, TimeSpan.FromSeconds(12)) ?? await ReadSetupAsync();
        if (!afterPhotos.Row("location").Ok)
        {
            var dump = await _adb.RunAsync(["shell", "dumpsys", "package", "com.suhel.photos"], _token);
            var lines = dump.Split('\n').Where(l => l.Contains("ACCESS_MEDIA_LOCATION") || l.Contains("READ_MEDIA_IMAGES")).Select(l => l.Trim());
            run.Note($"A3. DIAGNOSIS: the page says the location is not allowed ({afterPhotos}); Android says: {string.Join(" | ", lines)}");
        }

        if (afterPhotos.Row("location").Ok)
        {
            run.Note("A3. The photo location came together with the photos (same group on this phone): no second question");
        }
        else
        {
            await d.TapAsync("[data-testid=setup-button-location]");
            // Android may allow it silently (its group, the photos, is allowed already): then no question comes.
            var asked = await AnswerDialogAsync("A3-location", 8, PermissionButton.Allow);
            run.Note(asked is null ? "A3. Android allowed the photo location without a question (same group as the photos)" : "A3. Android asked for the photo location");
            await BackInTheAppAsync();
        }

        var location = await WaitSetupAsync(v => v.Row("location").Ok, TimeSpan.FromSeconds(15));
        run.Check(location is not null, "A3. Location in photos: \"Allowed\"");

        // Everything a backup needs is allowed now: the choice comes, above the rows and in sight, also while notifications are still off.
        await Task.Delay(800, _token); // the page scrolls to the card after it is drawn
        var notifications = await ReadSetupAsync();
        var offered = await SetupScreenProbe.ReadAsync(d.Page);
        run.Note($"A3. before notifications: {notifications}; {offered}");
        run.Check(offered is { ChoiceShown: true, ChoiceInView: true }, "A3. The card \"What to back up\" comes and is on the screen without scrolling");
        run.Check(offered.CameraOnlyChosen, "A3. A new install has \"Camera only\" chosen");
        await d.ShotAsync("A3-choice");

        // Notifications: Android 13+ asks; before that they are on already.
        if (!notifications.Row("notifications").Ok && notifications.Row("notifications").Button is not null)
        {
            await d.TapAsync("[data-testid=setup-button-notifications]");
            await AnswerDialogAsync("A3-notifications", PermissionButton.Allow);
            await BackInTheAppAsync();
            notifications = await WaitSetupAsync(v => v.Row("notifications").Ok, TimeSpan.FromSeconds(15)) ?? await ReadSetupAsync();
        }

        run.Check(notifications.Row("notifications").Ok, "A3. Notifications: \"Allowed\"");

        var ready = await ReadSetupAsync();
        run.Note($"A3. {ready}");
        run.Check(ready.Ready && ready.Rows.All(r => r.Ok && r.Button is null), "A3. Everything is allowed: backup is ready and no button is left");
        await d.ShotAsync("A3-ready");

        // The state is read again when the app comes back to the front, and after a restart.
        await _app.PressHomeAsync(_token);
        await Task.Delay(1200, _token);
        await _app.OpenFromLauncherAsync(_token);
        await Task.Delay(1500, _token);
        await d.ReconnectViewAsync();
        if (!await d.WaitAsync("setup-title", 10))
        {
            await OpenSetupScreenAsync();
        }

        var again = await ReadSetupAsync();
        run.Check(again.Ready, "A3. After Home and back, the screen still says backup is ready");

        await d.BackAsync();
        run.Check(await d.WaitAsync("backup-page"), "A3. Back goes back to the Backup tab");
        run.Check(await d.WaitAsync("backup-start", 20) && !await d.ExistsAsync("backup-stop"), "A3. No backup started by itself");
    }

    /// <summary>
    /// Android 14+: "Select photos and videos" opens the system photo picker. The check taps the first picture and the confirm button, like a
    /// person would. The pictures the picker shows are whatever the phone has (the emulator has the test pictures pushed before).
    /// </summary>
    // The system photo picker: Android 13 to 15 keep it in the media provider module, Android 16 in its own package (Compose: pictures only have a description).
    private static bool IsPickerPackage(string package) =>
        package.Contains("providers.media", StringComparison.Ordinal) || package.Contains("photopicker", StringComparison.Ordinal);

    private async Task PickInTheSystemPickerAsync()
    {
        for (var i = 0; i < 25; i++)
        {
            await Task.Delay(1000, _token);
            var xml = await DumpAsync();
            var nodes = PermissionDialog.Nodes(xml);
            if (nodes.Any(n => n.Package == PhoneApp.PackageId && n.Text.Length > 0))
            {
                return; // back in the app: the picker is gone
            }

            // A confirm button ("Add", "Done", "Allow") once a picture is picked; else the first picture of the grid.
            var confirm = nodes.FirstOrDefault(n => n.Text is "Add" or "Done" or "Select" or "Allow" && IsPickerPackage(n.Package));
            if (confirm is not null)
            {
                var (x, y) = confirm.Middle;
                await _adb.RunAsync(["shell", "input", "tap", x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture)], _token);
                _run.Note($"picker: tapped \"{confirm.Text}\"");
                continue;
            }

            var picture = nodes.FirstOrDefault(n => IsPickerPackage(n.Package) && (n.ResourceId.EndsWith("icon_thumbnail", StringComparison.Ordinal) || n.ResourceId.EndsWith("image_view", StringComparison.Ordinal) || n.Description.StartsWith("Photo taken", StringComparison.Ordinal)));
            if (picture is not null)
            {
                var (x, y) = picture.Middle;
                await _adb.RunAsync(["shell", "input", "tap", x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture)], _token);
                _run.Note("picker: tapped the first picture");
                continue;
            }

            _run.Note($"picker: nothing known on the screen yet: {PermissionDialog.Describe(xml)}");
        }
    }
}
