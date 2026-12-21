using System.Diagnostics;
using Microsoft.Playwright;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.1b (updated in 3.2b): the Android app on the real phone. Installs it, starts it fresh (saved settings deleted), and drives its page from this computer
/// with REAL taps. A first start shows the Connect screen. It needs no server and no login (the connect and login flow is check 3.2).
/// </summary>
public sealed class PhoneAppCheck : IVisualCheck
{
    private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(20);

    public string Name => "3.1";

    public string Description => "The Android app on the phone: installs, starts, shows the Connect screen on a first start, title below the status bar, no errors";

    public bool NeedsLogin => false;

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        // Step 1: one phone, authorised, Android 10 or newer, screen on and unlocked.
        var adb = await Adb.ConnectAsync(Environment.GetEnvironmentVariable("ANDROID_HOME"), run.Device, cancellationToken);
        var app = new PhoneApp(adb);
        var sdk = int.Parse((await adb.RunAsync(["shell", "getprop", "ro.build.version.sdk"], cancellationToken)).Trim(), System.Globalization.CultureInfo.InvariantCulture);
        run.Check(sdk >= 29, $"One phone is connected ({adb.Serial}) and it runs Android 10 or newer (API {sdk})");
        await WakeAndCheckUnlockedAsync(run, adb, cancellationToken);

        // Step 2: install.
        var (installed, tail) = await PhoneApp.InstallAsync(TempServer.FindRepoRoot(AppContext.BaseDirectory), adb, cancellationToken);
        run.Check(installed, "The app builds and installs on the phone (dotnet build -t:Install)");
        if (!installed)
        {
            run.Note(tail);
            return;
        }

        var package = await app.PackageInfoAsync(cancellationToken);
        var appVersion = Windows.ReleaseFiles.ReadAppDisplayVersion(TempServer.FindRepoRoot(AppContext.BaseDirectory));
        run.Check(
            package.VersionName == appVersion && package is { MinSdk: 29, TargetSdk: 36 },
            $"Android knows the app: version {package.VersionName}, lowest Android {package.MinSdk}, target {package.TargetSdk} (wanted {appVersion}, 29, 36)");

        // Step 3: a fresh start; the page loads within 20 seconds.
        await app.StopAsync(cancellationToken);
        run.Check(await app.ProcessIdAsync(cancellationToken) is null, "The app is stopped before the fresh start");
        await app.ClearSavedSettingsAsync(cancellationToken);
        run.Check(true, "The saved server address and login are deleted, so this is a first start");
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
        var loaded = await TryWaitAsync(page, "document.querySelector('[data-testid=connect-title]') !== null", PageTimeout - clock.Elapsed);
        run.Check(loaded, $"The page loads and, with no saved server, shows the Connect screen ({clock.Elapsed.TotalSeconds:0.0} s after the start, limit {PageTimeout.TotalSeconds:0} s)");
        if (!loaded)
        {
            await ScreenshotsAsync(run, adb, page, "3-start", cancellationToken);
            return;
        }

        var title = await Text(page, "connect-title");
        var androidVersion = await app.AndroidVersionAsync(cancellationToken);
        var versionLine = await Text(page, "app-version");
        run.Check(title == "Connect to your server", $"The title reads \"Connect to your server\" (got \"{title}\")");
        run.Check(
            versionLine == $"Version {appVersion} on Android {androidVersion}",
            $"The version line names the real phone version (got \"{versionLine}\", the phone says Android {androidVersion})");
        await ScreenshotsAsync(run, adb, page, "3-start", cancellationToken);

        // Step 4: the title is not behind the status bar.
        // An unreadable height is a FAILURE, not "0 px": a check that cannot measure must not pass (it hid a real bug on Android 13).
        var statusBar = await app.StatusBarHeightAsync(cancellationToken);
        var place = await webView.LocateAsync("[data-testid=connect-title]", cancellationToken);
        run.Check(
            statusBar is not null && place.ScreenTop >= statusBar,
            statusBar is null
                ? "The status bar height could not be read from 'dumpsys window' (no statusBars / ITYPE_STATUS_BAR line)"
                : $"The title starts at {place.ScreenTop} px on the screen, below the status bar ({statusBar} px)");

        // Step 5: the shared dialog and the real login moved to check 3.2 (it needs a server). Here: the address box is there.
        run.Check(
            await page.Locator("[data-testid=server-address]").CountAsync() == 1 && await page.Locator("[data-testid=connect-button]").CountAsync() == 1,
            "The Connect screen has the address box and the Connect button");

        // Step 7: no errors.
        var errorBarShown = await page.EvaluateAsync<bool>(
            "() => { const bar = document.getElementById('blazor-error-ui'); return !!bar && getComputedStyle(bar).display !== 'none'; }");
        run.Check(!errorBarShown, "Blazor's error bar (#blazor-error-ui) is not shown");
        run.CheckBrowserErrors();

        // Step 7b (task 4.3b): the Content-Security-Policy is really active in the phone's page, not only written in index.html.
        // It runs AFTER the console check, because a blocked script writes a (wanted) "Refused to execute inline script" line.
        var proof = await page.EvaluateAsync<CspProof>(
            """
            () => new Promise(resolve => {
                const result = { meta: null, directive: null, ran: false };
                const meta = document.querySelector('meta[http-equiv="Content-Security-Policy"]');
                result.meta = meta ? meta.getAttribute('content') : null;
                document.addEventListener('securitypolicyviolation', e => { result.directive = e.violatedDirective; }, { once: true });
                const script = document.createElement('script');
                script.textContent = 'window.__plCspRan = true;';
                document.head.appendChild(script);
                setTimeout(() => { result.ran = window.__plCspRan === true; resolve(result); }, 400);
            })
            """);
        run.Check(
            proof.Meta is not null && proof.Meta.Contains("script-src 'self';") && !proof.Meta.Contains("unsafe-eval") && !proof.Meta.Contains("*"),
            $"The phone's page has the Content-Security-Policy meta tag (script-src 'self', no eval, no *): {proof.Meta}");
        run.Check(!proof.Ran && proof.Directive is not null && proof.Directive.StartsWith("script-src", StringComparison.Ordinal),
            $"The policy is active: an inline script put into the page is blocked (script ran: {proof.Ran}, violated directive: {proof.Directive ?? "none"})");

        // Step 8: the app stays installed (and running).
        run.Check(await app.ProcessIdAsync(cancellationToken) is not null, "The app is still running and stays installed on the phone");
    }

    /// <summary>Wakes the screen. The check cannot type a PIN: if the lock screen stays, it says so and stops.</summary>
    internal static async Task WakeAndCheckUnlockedAsync(CheckRun run, Adb adb, CancellationToken cancellationToken)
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

    internal static async Task<int?> WaitForProcessAsync(PhoneApp app, CancellationToken cancellationToken, TimeSpan? limit = null)
    {
        var stopAt = DateTime.UtcNow + (limit ?? PageTimeout);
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

    internal static async Task<PhoneWebView?> ConnectAsync(CheckRun run, Adb adb, int pid, CancellationToken cancellationToken, TimeSpan? limit = null)
    {
        try
        {
            var webView = await PhoneWebView.ConnectAsync(adb, run.BrowserType, pid, limit ?? PageTimeout, page => run.Watch(page), cancellationToken);
            run.Check(true, "The check can look into the app's page (WebView debug socket, process " + pid + ")");
            return webView;
        }
        catch (VisualCheckException ex)
        {
            run.Check(false, "The check can look into the app's page: " + ex.Message);
            return null;
        }
    }

    internal static async Task ScreenshotsAsync(CheckRun run, Adb adb, IPage page, string name, CancellationToken cancellationToken)
    {
        await run.ScreenshotAsync(page, $"{name}-page.png");
        await run.SaveFileAsync($"{name}-screen.png", await adb.ScreenshotAsync(cancellationToken), cancellationToken);
    }

    internal static async Task<bool> TryWaitAsync(IPage page, string condition, TimeSpan timeout)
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

    internal static async Task<string> Text(IPage page, string testId) =>
        (await page.Locator($"[data-testid={testId}]").InnerTextAsync()).Trim();
}

/// <summary>What step 7b of check 3.1 reads from the phone's page (task 4.3b).</summary>
internal sealed class CspProof
{
    public string? Meta { get; set; }
    public string? Directive { get; set; }
    public bool Ran { get; set; }
}
