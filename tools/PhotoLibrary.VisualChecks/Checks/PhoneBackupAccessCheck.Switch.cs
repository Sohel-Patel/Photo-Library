using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 5.3e, step B13 of the Backup tab: the card "Automatic backup", the switch with Android's real jobs behind it, the help steps, and the
/// note "New: automatic backup" of an updated phone, each also at the biggest text size.
/// </summary>
public sealed partial class PhoneBackupAccessCheck
{
    private const string BiggestText = "2.0";

    private async Task StepB13AutomaticBackupAsync()
    {
        var run = _run;
        run.Note("---- B13. Automatic backup on the tab ----");
        var d = _d;
        if (!await OpenBackupTabFreshAsync("B13"))
        {
            return;
        }

        run.Check(await d.WaitAsync("backup-auto", 15), "B13. The card \"Automatic backup\" is on the tab");
        run.Check(await d.WaitAsync("backup-last-full", 15), $"B13. \"Last full backup\" is in sight: \"{await TextOfAsync("backup-last-full")}\"");
        if (await AttributeOfAsync("backup-auto", "data-on") != "true")
        {
            await d.TapAsync("[data-testid=backup-auto-switch]");
        }

        run.Check(await SwitchIsAsync(true), "B13. On: Android has the hourly job planned");
        await d.ShotAsync("B13-automatic-on");

        await d.TapAsync("[data-testid=backup-auto-help] summary");
        await Task.Delay(500, _token);
        run.Check(await d.Page.EvaluateAsync<bool>("() => document.querySelector('[data-testid=backup-auto-help]').open && document.querySelectorAll('[data-testid=backup-auto-help] li').length >= 3"),
            "B13. \"If it does not back up by itself\" opens the steps for this phone");
        await d.ShotAsync("B13-help-steps");

        await d.TapAsync("[data-testid=backup-auto-switch]");
        run.Check(await SwitchIsAsync(false), "B13. A real tap on the switch: off, and Android has no job of the app any more");
        run.Check(await d.ExistsAsync("backup-start") && await d.ExistsAsync("backup-last-full"), "B13. \"Backup now\" and \"Last full backup\" stay");
        await d.ShotAsync("B13-automatic-off");

        await d.TapAsync("[data-testid=backup-auto-switch]");
        run.Check(await SwitchIsAsync(true), "B13. On again: the job is planned again");

        // An updated phone, and the biggest text size.
        var fontBefore = (await _adb.RunAsync(["shell", "settings", "get", "system", "font_scale"], _token)).Trim();
        try
        {
            await _adb.RunAsync(["shell", "settings", "put", "system", "font_scale", BiggestText], _token);
            await _adb.RunAsync(["shell", "am", "force-stop", PhoneApp.PackageId], _token);
            var file = $"shared_prefs/{PhoneApp.PackageId}_preferences.xml";
            await QuietShellAsync($"run-as {PhoneApp.PackageId} sed -i -e '/backup.auto/d' -e 's#</map>#<boolean name=\"backup.auto\" value=\"false\" /><boolean name=\"backup.auto-note\" value=\"true\" /></map>#' {file}");
            if (!await OpenBackupTabFreshAsync("B13"))
            {
                return;
            }

            run.Check(await d.WaitAsync("backup-auto-new", 15) && await SwitchIsAsync(false), "B13. An updated phone: off, with the note \"New: automatic backup\"");
            await d.ShotAsync("B13-new-note-biggest-text");
            await d.TapAsync("[data-testid=backup-auto-turn-on]");
            run.Check(await SwitchIsAsync(true) && !await d.ExistsAsync("backup-auto-new"), "B13. \"Turn on\": on, and the note is gone");
            await d.Page.EvaluateAsync("() => document.querySelector('[data-testid=backup-auto]').scrollIntoView()");
            await d.ShotAsync("B13-card-biggest-text");
            run.Check(await d.Page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth"), "B13. Biggest text: nothing is wider than the screen");

            // The setup page has the same switch, after the permissions.
            await d.Page.EvaluateAsync("() => window.scrollTo(0, 0)");
            await d.TapAsync("[data-testid=backup-permissions-link]");
            run.Check(await d.WaitAsync("setup-auto", 15), "B13. The setup page has \"Automatic backup\" with its switch");
            await d.Page.EvaluateAsync("() => document.querySelector('[data-testid=setup-auto]').scrollIntoView()");
            await d.ShotAsync("B13-setup-page-biggest-text");
        }
        finally
        {
            await _adb.RunAsync(fontBefore == "null"
                ? ["shell", "settings", "delete", "system", "font_scale"]
                : ["shell", "settings", "put", "system", "font_scale", fontBefore], CancellationToken.None);
        }
    }

    // The page and Android together: the switch on the tab says so, and the hourly job is there or not.
    private async Task<bool> SwitchIsAsync(bool on)
    {
        for (var i = 0; i < 20; i++)
        {
            var shown = await AttributeOfAsync("backup-auto", "data-on") == (on ? "true" : "false");
            var planned = await PlannedAsync();
            if (shown && (on ? planned.Contains(HourlyJob) : planned.Count == 0))
            {
                return true;
            }

            await Task.Delay(500, _token);
        }

        return false;
    }
}
