using Microsoft.Playwright;
using PhotoLibrary.VisualChecks;

var checks = CheckList.All;

if (args is [] or ["--help"] or ["-h"])
{
    Console.WriteLine(VisualCheckOptions.Usage);
    Console.WriteLine("Checks:");
    foreach (var check in checks)
    {
        Console.WriteLine($"  {check.Name,-10} {check.Description}{(check.NeedsLogin ? "" : " (no login needed)")}");
    }

    return 0;
}

// Screenshots, temp copies, temp servers and the lock all live in <repo>\.local (see LocalFolders).
string shots;
try
{
    shots = LocalFolders.Shots;
}
catch (VisualCheckException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}

if (!VisualCheckOptions.TryParse(args, checks.Select(check => check.Name).ToList(), shots, out var options, out var error, Environment.GetEnvironmentVariable("PL_DEVICE")))
{
    Console.Error.WriteLine(error);
    Console.Error.WriteLine("Run with --help to see all options.");
    return 2;
}

var selected = checks.Single(check => check.Name == options!.CheckName);

// One check at a time (task 3.Rc-1): two checks share the phone, the ports and the temp folders. The lock is let go when this process ends.
// A check that another check starts as a second process (4.1-service) runs under its parent's lock.
var lockHolder = "";
using var checkLock = selected.RunsInsideAnotherCheck ? null : CheckLock.TryTake(CheckLock.DefaultFile, selected.Name, out lockHolder);
if (selected.RunsInsideAnotherCheck && !CheckLock.IsHeld(CheckLock.DefaultFile))
{
    Console.Error.WriteLine($"Check {selected.Name} is started by another check (see --help) and does not run on its own.");
    return 2;
}

if (!selected.RunsInsideAnotherCheck && checkLock is null)
{
    Console.Error.WriteLine(CheckLock.RefusalMessage(selected.Name, lockHolder));
    return 2;
}

// Only a check that logs in needs the dev login (a check against an empty server has no account to log in to).
DevCredentials? credentials = null;
if (selected.NeedsLogin && !DevCredentials.TryRead(DevCredentials.ReadFromEnvironment, out credentials, out error))
{
    Console.Error.WriteLine(error);
    return 2;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

Directory.CreateDirectory(options!.OutputFolder);
Console.WriteLine($"Check {selected.Name}: {selected.Description}");
Console.WriteLine($"Server: {options.Server}  Screenshots: {options.OutputFolder}");
Console.WriteLine();

using var http = new HttpClient { BaseAddress = options.Server };
try
{
    var api = selected.NeedsLogin ? await DevApi.LoginAsync(http, credentials!, stop.Token) : null;

    using var playwright = await Playwright.CreateAsync();
    await using var browser = await LaunchChromeAsync(playwright);

    int failures;
    await using (var run = new CheckRun(browser, options.Server, options.OutputFolder, Console.Out, credentials, options.Device))
    {
        await selected.RunAsync(run, api, stop.Token);
        await run.DisposeAsync(); // deletes the test pages now, so their PASS line is counted below
        failures = run.Failures;
    }

    Console.WriteLine();
    Console.WriteLine(failures == 0 ? "All steps passed." : $"{failures} step(s) failed.");
    return failures == 0 ? 0 : 1;
}
catch (VisualCheckException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}
catch (HttpRequestException ex)
{
    Console.Error.WriteLine($"Cannot reach the server at {options.Server}: {ex.Message}. Is it running?");
    return 2;
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    Console.Error.WriteLine("Stopped.");
    return 2;
}

// The installed Google Chrome, without a window. Playwright's own Chromium cannot play MP4 (H.264) videos.
static async Task<IBrowser> LaunchChromeAsync(IPlaywright playwright)
{
    try
    {
        return await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "chrome", Headless = true });
    }
    catch (PlaywrightException ex)
    {
        throw new VisualCheckException($"Cannot start Google Chrome. Is it installed? ({ex.Message.Split('\n')[0]})");
    }
}
