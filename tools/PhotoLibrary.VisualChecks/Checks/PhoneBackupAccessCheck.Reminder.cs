using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using PhotoLibrary.Contracts.Auth;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Check 5.3 <b>Part B</b> (task 5.3d): the reminder. It comes once per reason, says what the person can do, opens the Backup tab, and goes away after
/// a full backup. Only the reminder's own clock is moved by 5 days (Debug command <c>clock</c>); the server, the jobs and the login are real.
/// </summary>
public sealed partial class PhoneBackupAccessCheck
{
    private const int ReminderId = 3803;
    private const string WaitingTitle = "Your photos were not backed up for 5 days";

    private DevCredentials? _serverAdmin;

    private async Task ReminderStepsAsync()
    {
        await BackupCommandAsync("auto on", quiet: true);
        await ServerOffForDaysAsync();
        await ComesAgainAfterASuccessAsync();
        await LoginAndAccountAsync();
        await PhotoAccessTakenAwayAsync();
        await NotificationsNotAllowedAsync();
        await BackupCommandAsync("clock 0", quiet: true);
        AssertNoPlainRequest("R");
    }

    // ---- R1, R2: the server is off for days ----
    private async Task ServerOffForDaysAsync()
    {
        var run = _run;
        await PushNewAsync("PL53-21.jpg", 821);
        await StopServerAsync();
        await CloseAppAsync("R1");
        var outcome = await RunJobAsync("R1");
        run.Check(outcome == "did not run: ServerOff" && await NotificationAsync(ReminderId) is null, $"R1 the server is off since today: nothing is said ({outcome})");

        await BackupCommandAsync("clock 5", quiet: true);
        await CloseAppAsync("R1");
        await RunJobAsync("R1");
        await CheckReminderAsync("R1 after 5 days", WaitingTitle);
        var block = await NotificationAsync(ReminderId) ?? "";
        run.Check(block.Contains("Turn on your server PC and open the app at home.", StringComparison.Ordinal) && !block.Contains("PL53", StringComparison.Ordinal), "R1 it says what to do, without a file name");
        run.Check(block.Contains("backup-reminders", StringComparison.Ordinal), "R1 it is in its own channel");

        run.Check(await TapNotificationButtonAsync(WaitingTitle), "R2 the reminder was found in the shade and tapped with a real finger");
        await Task.Delay(3000, _token);
        if (_native)
        {
            var top = await _adb.RunAsync(["shell", "dumpsys activity activities | grep -E 'mResumedActivity|topResumedActivity'"], _token);
            run.Check(top.Contains(PhotoLibrary.VisualChecks.Phone.PhoneApp.PackageId, StringComparison.Ordinal), "R2 the app opens (its page cannot run on this Android)");
        }
        else
        {
            await _d.ReconnectViewAsync();
            run.Check(await _d.WaitConditionAsync("location.pathname === '/backup' && document.querySelector('[data-testid=backup-page]') !== null", TimeSpan.FromSeconds(60)), "R2 the tap opens the Backup tab, also while the server is off");
            run.Check(!await _d.ExistsAsync("backup-reminder"), "R2 no box in the app: notifications are allowed");
            await _d.ShotAsync("R2-opened-by-reminder");
            await _d.CloseViewAsync();
        }

        await CloseAppAsync("R2");
        await RunJobAsync("R2");
        run.Check(await NotificationAsync(ReminderId) is null, "R2 the next job does not say it a second time");
    }

    // ---- R3: a full backup ends it, and a new problem may be told ----
    private async Task ComesAgainAfterASuccessAsync()
    {
        var run = _run;
        _server = await StartAutomaticServerAsync();
        run.Check(await RunJobAsync("R3") == "ran: Complete", "R3 the server is back: the job backs up");
        await PushNewAsync("PL53-22.jpg", 822);
        await StopServerAsync();
        await CloseAppAsync("R3");
        await RunJobAsync("R3");
        await CheckReminderAsync("R3 after a full backup a new wait of 5 days", WaitingTitle);
        _server = await StartAutomaticServerAsync();
        run.Check(await RunJobAsync("R3") == "ran: Complete", "R3 the server is back again");
        run.Check(await NotificationAsync(ReminderId) is null, "R3 the full backup removes the reminder by itself");
    }

    // ---- R4, R5: the login ended, the account is turned off ----
    private async Task LoginAndAccountAsync()
    {
        var run = _run;
        foreach (var (label, action, title, seed) in new[]
        {
            ("R4 the login was ended", "sign-out", "Log in again to go on with the backup", 823),
            ("R5 the account is turned off", "disable", "Your account is turned off", 824),
        })
        {
            await CloseAppAsync(label[..2]);
            var photo = await PushNewAsync($"PL53-{seed}.jpg", seed);
            await AdminUserActionAsync(action);
            await RunJobAsync(label[..2]);
            await CheckReminderAsync(label, title);
            await Task.Delay(2000, _token);
            run.Check((await PlannedAsync()).Count == 0, $"{label}: no job is planned any more");
            if (action == "disable")
            {
                await AdminUserActionAsync("enable");
            }

            await _app.OpenFromLauncherAsync(_token);
            await WaitProcessAsync();
            await PairAgainAsync(label);
            await CloseAppAsync(label[..2]);
            var outcome = await RunJobAsync(label[..2]);

            // Android may run the hourly job by itself as soon as it is planned again: then this one finds nothing to do.
            run.Check(outcome is "ran: Complete" or "did not run: NothingWaiting", $"{label}: logged in again, the backup goes on ({outcome})");
            CheckServerHas(label, photo);
            run.Check(await NotificationAsync(ReminderId) is null, $"{label}: the reminder is gone after the full backup");
        }
    }

    // ---- R6: the permission for the photos ----
    private async Task PhotoAccessTakenAwayAsync()
    {
        var run = _run;
        await CloseAppAsync("R6");
        foreach (var permission in _api >= 33 ? new[] { "READ_MEDIA_IMAGES", "READ_MEDIA_VIDEO" } : ["READ_EXTERNAL_STORAGE"])
        {
            await _adb.RunAsync(["shell", "pm", "revoke", Phone.PhoneApp.PackageId, "android.permission." + permission], _token);
        }

        var outcome = await RunJobAsync("R6");
        await CheckReminderAsync($"R6 no access to the photos ({outcome})", "Backup needs access to your photos");
        await GivePermissionsAsync();
        outcome = await RunJobAsync("R6");
        run.Check(outcome is "ran: Complete" or "did not run: NothingWaiting" && await NotificationAsync(ReminderId) is null, $"R6 access is given again: the reminder is gone ({outcome})");
    }

    // ---- R7: notifications are not allowed (Android 13+ asks for them) ----
    private async Task NotificationsNotAllowedAsync()
    {
        var run = _run;
        if (_native || _api < 33)
        {
            run.Note("R7 the box in the app needs a phone whose page can run, with Android 13 or newer");
            return;
        }

        await PushNewAsync("PL53-25.jpg", 825);
        await StopServerAsync();
        await CloseAppAsync("R7");
        await _adb.RunAsync(["shell", "pm", "revoke", Phone.PhoneApp.PackageId, "android.permission.POST_NOTIFICATIONS"], _token);
        await RunJobAsync("R7");
        run.Check(await NotificationAsync(ReminderId) is null, "R7 notifications are not allowed: none is shown");
        if (await OpenBackupTabFreshAsync("R7"))
        {
            run.Check(await _d.WaitAsync("backup-reminder", 20) && (await TextOfAsync("backup-reminder"))?.Contains(WaitingTitle, StringComparison.Ordinal) == true, "R7 the Backup tab shows the same words in a box");
            await _d.ShotAsync("R7-reminder-box");
        }

        await _d.CloseViewAsync();
        await _adb.RunAsync(["shell", "pm", "grant", Phone.PhoneApp.PackageId, "android.permission.POST_NOTIFICATIONS"], _token);
        _server = await StartAutomaticServerAsync();
        await CloseAppAsync("R7");
        run.Check(await RunJobAsync("R7") == "ran: Complete", "R7 the server is back: everything is backed up at the end");
    }

    private async Task CheckReminderAsync(string label, string title)
    {
        string? block = null;
        await UntilAsync(async () => (block = await NotificationAsync(ReminderId)) is not null, TimeSpan.FromSeconds(10));
        _run.Check(block?.Contains(title, StringComparison.Ordinal) == true, $"{label}: one notification \"{title}\"");
    }

    private async Task PairAgainAsync(string label)
    {
        using var api = new PairingApi(_server!.Address, _credentials);
        var link = (await api.MakeCodeAsync(_token)).PairingLink;
        var answer = await BackupCommandAsync($"pair {link}", quiet: true); // never printed: it holds the code
        _run.Check(answer.StartsWith("pair=Paired", StringComparison.Ordinal), $"{label}: the phone is logged in again ({answer.Split(' ')[0]})");
        _run.Check(await UntilAsync(async () => (await PlannedAsync()).SequenceEqual([HourlyJob, NewPhotoJob]), TimeSpan.FromSeconds(20)), $"{label}: both jobs are planned again");
    }

    /// <summary>What the admin does on the Users page: "sign-out", "disable" or "enable" for the phone's person.</summary>
    private async Task AdminUserActionAsync(string action)
    {
        using var http = new HttpClient { BaseAddress = _server!.Address };
        using var login = await http.PostAsJsonAsync(
            "api/v1/auth/login",
            new LoginRequest { UserName = _serverAdmin!.UserName, Password = _serverAdmin.Password, DeviceName = Accounts.CheckAccounts.AdminDeviceName },
            _token);
        login.EnsureSuccessStatusCode();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await login.Content.ReadFromJsonAsync<TokenResponse>(_token))!.AccessToken);
        var users = await http.GetFromJsonAsync<JsonElement>("api/v1/admin/users", _token);
        var list = users.ValueKind == JsonValueKind.Array ? users : users.GetProperty("users");
        var id = list.EnumerateArray().First(user => user.GetProperty("userName").GetString() == _credentials.UserName).GetProperty("id").GetGuid();
        using var response = await http.PostAsync($"api/v1/admin/users/{id}/{action}", null, _token);
        response.EnsureSuccessStatusCode();
    }
}
