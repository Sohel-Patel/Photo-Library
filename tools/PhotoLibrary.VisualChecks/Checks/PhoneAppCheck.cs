using System.Diagnostics;
using Microsoft.Playwright;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.1b: the Android app on the real phone. Installs it, starts it fresh, and drives its page from this computer
/// with REAL taps. It does not use the server (the app has no connection to it yet), so no login is needed.
/// </summary>
public sealed class PhoneAppCheck : IVisualCheck
{
    private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(20);

    public string Name => "3.1";

    public string Description => "The Android app on the phone: installs, starts, shows its page, and the shared dialog answers real taps";

    public bool NeedsLogin => false;

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        // Step 1: one phone, authorised, Android 10 or newer, screen on and unlocked.
        var adb = await Adb.ConnectAsync(Environment.GetEnvironmentVariable("ANDROID_HOME"), cancellationToken);
        var app = new PhoneApp(adb);
        var sdk = int.Parse((await adb.RunAsync(["shell", "getprop", "ro.build.version.sdk"], cancellationToken)).Trim(), System.Globalization.CultureInfo.InvariantCulture);
        run.Check(sdk >= 29, $"One phone is connected ({adb.Serial}) and it runs Android 10 or newer (API {sdk})");
        await WakeAndCheckUnlockedAsync(run, adb, cancellationToken);

        // Step 2: install.
        var (installed, tail) = await PhoneApp.InstallAsync(TempServer.FindRepoRoot(AppContext.BaseDirectory), cancellationToken);
        run.Check(installed, "The app builds and installs on the phone (dotnet build -t:Install)");
        if (!installed)
        {
            run.Note(tail);
            return;
        }

        var package = await app.PackageInfoAsync(cancellationToken);
        run.Check(
            package is { VersionName: "0.1", MinSdk: 29, TargetSdk: 36 },
            $"Android knows the app: version {package.VersionName}, lowest Android {package.MinSdk}, target {package.TargetSdk} (wanted 0.1, 29, 36)");

        // Step 3: a fresh start; the page loads within 20 seconds.
        await app.StopAsync(cancellationToken);
        run.Check(await app.ProcessIdAsync(cancellationToken) is null, "The app is stopped before the fresh start");
        var clock = Stopwatch.StartNew();
        await app.StartAsync(cancellationToken);
        var pid = await WaitForProcessAsync(app, cancellationToken);
        if (pid is null)
        {
            run.Check(false, "The app starts (it has a process)");
            return;
        }

        await using var webView = await ConnectAsync(run, adb, pid.Value, cancellationToken);
        if (webView is null)
        {
            return;
        }

        var page = webView.Page;
        var loaded = await TryWaitAsync(page, "document.querySelector('[data-testid=app-title]') !== null", PageTimeout - clock.Elapsed);
        run.Check(loaded, $"The page loads and shows its title ({clock.Elapsed.TotalSeconds:0.0} s after the start, limit {PageTimeout.TotalSeconds:0} s)");
        if (!loaded)
        {
            await ScreenshotsAsync(run, adb, page, "3-start", cancellationToken);
            return;
        }

        var title = await Text(page, "app-title");
        var androidVersion = await app.AndroidVersionAsync(cancellationToken);
        var versionLine = await Text(page, "app-version");
        run.Check(title == "PhotoLibrary", $"The title reads \"PhotoLibrary\" (got \"{title}\")");
        run.Check(
            versionLine == $"Version 0.1 on Android {androidVersion}",
            $"The version line names the real phone version (got \"{versionLine}\", the phone says Android {androidVersion})");
        await ScreenshotsAsync(run, adb, page, "3-start", cancellationToken);

        // Step 4: the title is not behind the status bar.
        var statusBar = await app.StatusBarHeightAsync(cancellationToken) ?? 0;
        var place = await webView.LocateAsync("[data-testid=app-title]", cancellationToken);
        run.Check(
            place.ScreenTop >= statusBar,
            $"The title starts at {place.ScreenTop} px on the screen, below the status bar ({statusBar} px)");

        // Steps 5 and 6: real taps on the button and on both dialog buttons.
        await AnswerAsync(run, adb, webView, "confirm-ok", "OK", "5", cancellationToken);
        await AnswerAsync(run, adb, webView, "confirm-cancel", "Cancel", "6", cancellationToken);

        // Step 7: no errors.
        var errorBarShown = await page.EvaluateAsync<bool>(
            "() => { const bar = document.getElementById('blazor-error-ui'); return !!bar && getComputedStyle(bar).display !== 'none'; }");
        run.Check(!errorBarShown, "Blazor's error bar (#blazor-error-ui) is not shown");
        run.CheckBrowserErrors();

        // Step 8: the app stays installed (and running).
        run.Check(await app.ProcessIdAsync(cancellationToken) is not null, "The app is still running and stays installed on the phone");
    }

    /// <summary>Taps the button, sees the dialog, taps one answer button, and reads the page's answer.</summary>
    private static async Task AnswerAsync(CheckRun run, Adb adb, PhoneWebView webView, string answerButton, string answer, string step, CancellationToken cancellationToken)
    {
        var page = webView.Page;
        await webView.TapAsync("[data-testid=open-dialog]", cancellationToken);
        var opened = await TryWaitAsync(page, "document.querySelector('dialog[data-testid=confirm-dialog]')?.open === true", TimeSpan.FromSeconds(5));
        run.Check(opened, $"[step {step}] A tap on \"Test the shared dialog\" opens the shared dialog");
        if (!opened)
        {
            await ScreenshotsAsync(run, adb, page, $"{step}-dialog-missing", cancellationToken);
            return;
        }

        await ScreenshotsAsync(run, adb, page, $"{step}-dialog-open", cancellationToken);
        await webView.TapAsync($"[data-testid={answerButton}]", cancellationToken);
        var closed = await TryWaitAsync(page, "document.querySelector('dialog[data-testid=confirm-dialog]') === null", TimeSpan.FromSeconds(5));
        run.Check(closed, $"[step {step}] A tap on {answer} closes the dialog");

        var answered = await TryWaitAsync(page, $"document.querySelector('[data-testid=dialog-answer]')?.textContent === 'Answer: {answer}'", TimeSpan.FromSeconds(5));
        run.Check(answered, $"[step {step}] The page says \"Answer: {answer}\" (got \"{await TextOrNone(page, "dialog-answer")}\")");
        await ScreenshotsAsync(run, adb, page, $"{step}-answer-{answer.ToLowerInvariant()}", cancellationToken);
    }

    /// <summary>Wakes the screen. The check cannot type a PIN: if the lock screen stays, it says so and stops.</summary>
    private static async Task WakeAndCheckUnlockedAsync(CheckRun run, Adb adb, CancellationToken cancellationToken)
    {
        await adb.RunAsync(["shell", "input", "keyevent", "KEYCODE_WAKEUP"], cancellationToken);
        await adb.RunAsync(["shell", "wm", "dismiss-keyguard"], cancellationToken);
        await Task.Delay(1000, cancellationToken);
        var locked = PhoneScreen.IsLocked(await adb.RunAsync(["shell", "dumpsys", "window"], cancellationToken));
        run.Check(!locked, "The screen is on and unlocked");
        if (locked)
        {
            throw new VisualCheckException("The phone is locked. Unlock it (the check cannot type a PIN) and run the check again.");
        }
    }

    private static async Task<int?> WaitForProcessAsync(PhoneApp app, CancellationToken cancellationToken)
    {
        var stopAt = DateTime.UtcNow + PageTimeout;
        while (DateTime.UtcNow < stopAt)
        {
            if (await app.ProcessIdAsync(cancellationToken) is { } pid)
            {
                return pid;
            }

            await Task.Delay(300, cancellationToken);
        }

        return null;
    }

    private static async Task<PhoneWebView?> ConnectAsync(CheckRun run, Adb adb, int pid, CancellationToken cancellationToken)
    {
        try
        {
            var webView = await PhoneWebView.ConnectAsync(adb, run.BrowserType, pid, PageTimeout, page => run.Watch(page), cancellationToken);
            run.Check(true, "The check can look into the app's page (WebView debug socket, process " + pid + ")");
            return webView;
        }
        catch (VisualCheckException ex)
        {
            run.Check(false, "The check can look into the app's page: " + ex.Message);
            return null;
        }
    }

    private static async Task ScreenshotsAsync(CheckRun run, Adb adb, IPage page, string name, CancellationToken cancellationToken)
    {
        await run.ScreenshotAsync(page, $"{name}-page.png");
        await run.SaveFileAsync($"{name}-screen.png", await adb.ScreenshotAsync(cancellationToken), cancellationToken);
    }

    private static async Task<bool> TryWaitAsync(IPage page, string condition, TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero)
        {
            return false;
        }

        try
        {
            await page.WaitForFunctionAsync($"() => {condition}", null, new PageWaitForFunctionOptions { Timeout = (float)timeout.TotalMilliseconds });
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private static async Task<string> Text(IPage page, string testId) =>
        (await page.Locator($"[data-testid={testId}]").InnerTextAsync()).Trim();

    private static async Task<string> TextOrNone(IPage page, string testId) =>
        await page.Locator($"[data-testid={testId}]").CountAsync() == 0 ? "(nothing)" : await Text(page, testId);
}
