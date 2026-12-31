using System.Globalization;
using System.Text.RegularExpressions;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>One element of a <c>uiautomator dump</c> with what Part R needs: its words, its kind, whether it can be tapped, and its place.</summary>
public sealed record ScreenNode(string Text, string Class, bool Clickable, bool Enabled, bool Password, int Left, int Top, int Right, int Bottom, string Description = "")
{
    /// <summary>What a screen reader says for it: its words, or its description when it has no words.</summary>
    public string Spoken => Text.Length > 0 ? Text : Description;

    public (int X, int Y) Middle => ((Left + Right) / 2, (Top + Bottom) / 2);

    public bool IsField => Class.EndsWith("EditText", StringComparison.Ordinal);

    /// <summary>The element has a place on the screen (the words inside a button or a tab often have none: the box around them has it).</summary>
    public bool HasPlace => Right > Left && Bottom > Top;
}

/// <summary>Reads a <c>uiautomator dump</c> into <see cref="ScreenNode"/>s. Pure reading (tested without a phone).</summary>
public static partial class ScreenNodes
{
    [GeneratedRegex("<node [^>]*>")]
    private static partial Regex NodePattern();

    [GeneratedRegex(@"(?<name>[\w-]+)=""(?<value>[^""]*)""")]
    private static partial Regex AttributePattern();

    public static IReadOnlyList<ScreenNode> Parse(string uiautomatorXml)
    {
        var nodes = new List<ScreenNode>();
        foreach (Match node in NodePattern().Matches(uiautomatorXml))
        {
            var attributes = AttributePattern().Matches(node.Value).ToDictionary(m => m.Groups["name"].Value, m => System.Net.WebUtility.HtmlDecode(m.Groups["value"].Value), StringComparer.Ordinal);
            if (!attributes.TryGetValue("bounds", out var bounds) || Regex.Match(bounds, @"^\[(\d+),(\d+)\]\[(\d+),(\d+)\]$") is not { Success: true } b)
            {
                continue;
            }

            static int N(Group g) => int.Parse(g.Value, CultureInfo.InvariantCulture);
            attributes.TryGetValue("text", out var text);
            attributes.TryGetValue("class", out var cls);
            nodes.Add(new ScreenNode(
                text ?? "",
                cls ?? "",
                attributes.GetValueOrDefault("clickable") == "true",
                attributes.GetValueOrDefault("enabled", "true") == "true",
                attributes.GetValueOrDefault("password") == "true",
                N(b.Groups[1]), N(b.Groups[2]), N(b.Groups[3]), N(b.Groups[4]),
                attributes.GetValueOrDefault("content-desc") ?? ""));
        }

        return nodes;
    }
}

/// <summary>
/// Task 3.8e, check 3.8 <b>Part R</b>: the RELEASE build of the app on the real phone. The Release app has no debug link for the page and no Debug
/// commands, so it is driven the way a person uses it: <c>uiautomator dump</c> to read the screen (every word of the page is a node), real finger taps
/// (<c>adb shell input tap</c>), the phone keyboard (<c>input text</c>), and Android's real permission questions. What happened is read from the SYSTEM
/// (the notification, the service, the wake and Wi-Fi locks) and from the SERVER (byte-identical copies of the files), never from the app's own words
/// alone. Afterwards the Debug app is put back (the clean-up installs it new).
/// </summary>
public sealed partial class PhoneBackupAccessCheck
{
    private async Task<IReadOnlyList<ScreenNode>> ScreenAsync() => ScreenNodes.Parse(await DumpAsync());

    private async Task<ScreenNode?> WaitScreenNodeAsync(Func<ScreenNode, bool> match, int seconds)
    {
        var stop = DateTime.UtcNow.AddSeconds(seconds);
        do
        {
            try
            {
                if ((await ScreenAsync()).FirstOrDefault(match) is { } found)
                {
                    return found;
                }
            }
            catch (VisualCheckException)
            {
                // the screen is changing ("could not get idle state"): look again
            }

            await Task.Delay(700, _token);
        }
        while (DateTime.UtcNow < stop);

        return null;
    }

    /// <summary>An element with these words that has a place on the screen: its own text (a button) or its description (a tab: the text inside it has no box).</summary>
    private static Func<ScreenNode, bool> Words(string text) => n => n.HasPlace && (n.Text == text || n.Description == text);

    private static Func<ScreenNode, bool> WordsStartWith(string text) => n => n.Text.StartsWith(text, StringComparison.Ordinal);

    private LinkProxy? _secureProxy;

    /// <summary>
    /// The Release app begins only with HTTPS: the server gets an encrypted port, and a second go-between carries it to the phone. The app is still
    /// typed the plain address and moves over by itself.
    /// </summary>
    private async Task UseHttpsForTheReleaseAppAsync()
    {
        var tlsPort = PublishedServer.FindFreePort();
        await RestartServerAsync(["--HttpsPort", tlsPort.ToString(CultureInfo.InvariantCulture)]);
        _secureProxy = new LinkProxy(LinkProxy.FindFreePort()) { Target = tlsPort };
        _secureProxy.Start();
        await _d.LinkAsync(tlsPort, _secureProxy.Port); // the phone calls it by the port that the server names
    }

    private async Task<bool> ScreenHasAsync(Func<ScreenNode, bool> match) => (await ScreenAsync()).Any(match);

    private async Task TapAtAsync(ScreenNode node)
    {
        var (x, y) = node.Middle;
        await _adb.RunAsync(["shell", "input", "tap", x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture)], _token);
        await Task.Delay(700, _token);
    }

    /// <summary>Waits for an element with these words and taps it with a real finger. Throws when it does not come.</summary>
    private async Task TapWordsAsync(string text, int seconds = 25)
    {
        var node = await FindInViewAsync(Words(text), seconds)
            ?? throw new VisualCheckException($"The Release app's screen has no \"{text}\" (in {seconds} s). It shows: {string.Join(" | ", (await ScreenAsync()).Where(n => n.Text.Length > 0).Select(n => n.Text).Take(14))}");
        await TapAtAsync(node);
    }

    /// <summary>Taps a text field and types with the phone keyboard (the check's own server, the check's own user).</summary>
    private async Task TypeIntoFieldAsync(int fieldNumber, string text)
    {
        var fields = (await ScreenAsync()).Where(n => n.IsField).OrderBy(n => n.Top).ToList();
        if (fields.Count <= fieldNumber)
        {
            throw new VisualCheckException($"The screen has {fields.Count} text field(s), the check needs number {fieldNumber + 1}.");
        }

        await TapAtAsync(fields[fieldNumber]);

        // The keyboard slides in now. On the emulator its first drawing can hold the app for seconds; a letter typed into that moment is entered twice
        // and Android says "isn't responding" (check 5.4, 2026-12-30). Reading the screen only works when the app answers again.
        await Task.Delay(1500, _token);
        await WaitScreenNodeAsync(n => n.IsField, 30);
        await _app.TypeTextAsync(text, _token);
        await Task.Delay(500, _token);
    }

    /// <summary>One finger swipe: <paramref name="up"/> = the finger goes up, so the page shows what is further down.</summary>
    private async Task SwipePageAsync(bool up)
    {
        var (fromY, toY) = up ? (1500, 900) : (900, 1500);
        await _adb.RunAsync(["shell", "input", "swipe", "540", fromY.ToString(CultureInfo.InvariantCulture), "540", toY.ToString(CultureInfo.InvariantCulture), "350"], _token);
        await Task.Delay(900, _token);
    }

    private async Task PartRAsync()
    {
        var run = _run;
        run.Note("---- Part R: the Release build, driven with uiautomator and real taps ----");
        if (_isEmulator)
        {
            run.Skip("Part R runs on the real phone (the Release build is the app the owner uses)");
            return;
        }

        if (_native)
        {
            run.Skip("Part R needs the app's page; this phone's WebView is too old");
            return;
        }

        await _d.CloseViewAsync();
        await _app.StopAsync(_token);
        await UseHttpsForTheReleaseAppAsync();
        await _app.UninstallIfInstalledAsync(_token);
        var (installed, tail) = await PhoneApp.InstallAsync(_repoRoot, _adb, _token, release: true);
        run.Check(installed, "R1. The RELEASE app builds and installs (-c Release; Debug was removed first: the two are signed differently)");
        if (!installed)
        {
            run.Note(tail);
            return;
        }

        await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, _adb, _token);
        var package = await _adb.RunAsync(["shell", "dumpsys", "package", PhoneApp.PackageId], _token);
        run.Check(!Regex.IsMatch(package, @"flags=\[[^\]]*\bDEBUGGABLE\b"), "R1. Android says the installed app is NOT debuggable");
        var runAs = await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} ls 2>&1; true"], _token);
        run.Check(runAs.Contains("not debuggable", StringComparison.OrdinalIgnoreCase), $"R1. run-as is refused, as it is for a real release app ({runAs.Trim().ReplaceLineEndings(" ")})");

        await _adb.RunAsync(["shell", "logcat", "-c"], _token);
        await _app.OpenFromLauncherAsync(_token);
        var pid = await WaitProcessAsync();
        var devtools = await _adb.RunAsync(["shell", "cat /proc/net/unix | grep -c webview_devtools_remote_" + (pid?.ToString(CultureInfo.InvariantCulture) ?? "0") + "; true"], _token);
        run.Check(devtools.Trim() == "0", $"R1. The Release app's page has no debug link (webview_devtools_remote_{pid}: {devtools.Trim()} sockets)");

        // ---- R2: connect and log in, with real taps and the keyboard ----
        run.Check(await WaitScreenNodeAsync(Words("Connect to your server"), 40) is not null, "R2. A first start shows \"Connect to your server\"");
        await SaveScreenAsync("R2-connect");
        await TypeIntoFieldAsync(0, $"127.0.0.1:{_proxy!.Port}");
        await _adb.RunAsync(["shell", "input", "keyevent", "KEYCODE_ENTER"], _token); // the keyboard's own action key sends the form
        var passwordField = await WaitScreenNodeAsync(n => n.IsField && n.Password, 15);
        if (passwordField is null)
        {
            run.Note("R2. Enter did not send the form; tapping the Connect button as a person would (the screen: " + await ScreenWordsAsync() + ")");
            await TapWordsAsync("Connect");
            passwordField = await WaitScreenNodeAsync(n => n.IsField && n.Password, 40);
        }
        run.Check(passwordField is not null, "R2. Connect leads to the login page (it has a password field)" + (passwordField is null ? " - the screen shows: " + await ScreenWordsAsync() : ""));
        await SaveScreenAsync("R2-login");
        if (passwordField is null)
        {
            return;
        }

        await TypeIntoFieldAsync(0, _credentials.UserName);
        await TypeIntoFieldAsync(1, _credentials.Password);
        await _adb.RunAsync(["shell", "input", "keyevent", "KEYCODE_ENTER"], _token);
        var inApp = await WaitScreenNodeAsync(Words("Photos"), 40);
        if (inApp is null)
        {
            // Google's "Save password?" sheet may be in front: Back closes it.
            await _app.PressBackAsync(_token);
            inApp = await WaitScreenNodeAsync(Words("Photos"), 25);
        }

        run.Check(inApp is not null, "R2. Login opens the app (the bottom bar is there)");
        await SaveScreenAsync("R2-photos");
        if (inApp is null)
        {
            return;
        }

        var tabs = new[] { "Photos", "Backup", "Trash", "Settings" };
        var screen = await ScreenAsync();
        run.Check(tabs.All(t => screen.Any(Words(t))), "R2. The bottom bar has the four tabs (Photos, Backup, Trash, Settings)");

        // ---- R3: the permissions, Android's real questions ----
        var onBackup = await TapUntilAsync("Backup", n => n.Text == "Set up backup" || n.Text == "Backup now", "R3-backup-tab");
        if (!onBackup)
        {
            run.Check(false, "R3. A real tap on the Backup tab opens it (tried three times): the screen shows " + await ScreenWordsAsync());
            return;
        }

        run.Check(await WaitScreenNodeAsync(Words("Set up backup"), 30) is not null, "R3. Nothing is allowed yet: the Backup tab shows the \"Set up backup\" card");
        await SaveScreenAsync("R3-backup-tab-setup");
        await TapWordsAsync("Set up backup");
        // Every button the page offers, one after the other, until it says that backup is ready. On this phone Android allows the photo location
        // silently when that button is tapped (no question), and asks about notifications (Android 13+).
        // "Ready" needs no notification permission (a backup runs without it); this part wants the notification too, so it is allowed as well.
        // Once everything else is allowed the card "What to back up" comes in above the rows (task 5.2d), so the notification button is below
        // the first screen: "ready" counts as the end only after two swipes down that show no button.
        var readySeen = false;
        var swipesSinceReady = 0;
        for (var round = 0; round < 12; round++)
        {
            var present = (await ScreenAsync()).Where(n => n.HasPlace).Select(n => n.Text).ToHashSet();
            readySeen |= present.Any(t => t.StartsWith("Backup is ready", StringComparison.Ordinal));
            var next = new[] { "Allow photos and videos", "Allow all", "Allow photo location", "Allow notifications" }.FirstOrDefault(present.Contains);
            if (next is null)
            {
                if (readySeen && swipesSinceReady >= 2)
                {
                    break;
                }

                await SwipePageAsync(up: true);
                swipesSinceReady += readySeen ? 1 : 0;
                continue;
            }

            swipesSinceReady = 0;
            await TapWordsAsync(next);
            var answered = await AnswerDialogAsync($"R3-{round}", 8, PermissionButton.AllowAll, PermissionButton.Allow);
            run.Note(answered is null ? $"R3. \"{next}\": Android allowed without a question" : $"R3. \"{next}\": Android asked, the check pressed {answered}");
            await Task.Delay(1500, _token);
        }

        await SwipePageAsync(up: false); // back to the top: the headline and the choice are there
        await SwipePageAsync(up: false);
        var ready = await WaitScreenNodeAsync(n => n.Text.StartsWith("Backup is ready", StringComparison.Ordinal), 30);
        await SaveScreenAsync("R3-setup-ready");
        run.Check(ready is not null, "R3. After the real questions the setup page says \"Backup is ready\"");
        await TapWordsAsync("Everything"); // a new install backs up "Camera only" (task 5.2d); the test files are not in the camera folder
        await Task.Delay(1500, _token);
        await SaveScreenAsync("R3-setup-everything");
        await _app.PressBackAsync(_token);
        run.Check(await WaitScreenNodeAsync(Words("Backup now"), 30) is not null, "R3. Back goes to the Backup tab, which offers \"Backup now\"");

        // ---- R4: a backup, with a file big enough to watch ----
        var small = new[]
        {
            Describe(MakePictureWithPlace("PL38e-rel-1.jpg", 581), hasPlace: true, isVideo: false),
            Describe(MakePictureWithoutPlace("PL38e-rel-2.jpg", 582), hasPlace: false, isVideo: false),
        };
        var big = MakeBigPicture("PL38e-rel-big.jpg", 583, BigMegabytes);
        foreach (var file in small.Append(big))
        {
            await PushAsync(file);
        }

        // The tab reads the phone's list when it opens: leave and come back.
        await TapUntilAsync("Photos", n => n.Text.StartsWith("No photos yet", StringComparison.Ordinal) || n.Text == "Server is on", "R4-photos-tab");
        await Task.Delay(1500, _token);
        await TapUntilAsync("Backup", n => n.Text == "Backup now", "R4-backup-tab");
        var start = await FindInViewAsync(n => n.HasPlace && n.Text == "Backup now" && n.Enabled, 60);
        run.Check(start is not null, "R4. \"Backup now\" can be tapped (the server is on)");
        await SaveScreenAsync("R4-before");
        if (start is null)
        {
            return;
        }

        _secureProxy!.MaxBytesPerSecondToServer = 3 * Megabyte; // the app sends over the encrypted connection
        await TapAtAsync(start);
        var stop = await WaitScreenNodeAsync(Words("Stop"), 40);
        run.Check(stop is not null, "R4. A real tap on \"Backup now\": the Stop button appears");
        run.Check(await WaitScreenNodeAsync(WordsStartWith("Sending "), 120) is not null, "R4. The page says \"Sending x of y\"");

        run.Check(await ServiceRunningAsync(), "R4. The foreground service is running (dumpsys activity services)");
        var locks = await SystemLocksAsync();
        run.Check(locks.Wake && locks.Wifi, $"R4. The wake lock and the Wi-Fi lock are held while it runs (wake {locks.Wake}, Wi-Fi {locks.Wifi})");
        await Task.Delay(2500, _token);
        var notification = await NotificationAsync();
        run.Check(notification is not null, "R4. The backup notification is posted (id 3801)");
        if (notification is not null)
        {
            run.Check(notification.Contains("channel=backup", StringComparison.Ordinal) && notification.Contains("importance=2", StringComparison.Ordinal), "R4. It is in the quiet channel \"backup\"");
            run.Check(notification.Contains("\"Stop\"", StringComparison.Ordinal) && notification.Contains("Backing up photos", StringComparison.Ordinal), "R4. It says \"Backing up photos\" and has a Stop button");
            var flags = NotificationFlags(notification);
            run.Check(flags.Ongoing && flags.Foreground, "R4. It is ongoing and belongs to the foreground service");
        }

        await SaveScreenAsync("R4-running");

        // Stop with a real finger, in the Release app.
        if (await FindInViewAsync(Words("Stop"), 10) is { } stopButton)
        {
            await TapAtAsync(stopButton);
        }

        run.Check(await WaitScreenNodeAsync(n => n.Text == "Backup now" && n.Enabled, 60) is not null, "R4. A real tap on Stop ends the run: \"Backup now\" is back");
        await SaveScreenAsync("R4-stopped");
        await AssertNothingHeldAsync("R4 (Stop)", askTheApp: false);

        // Again, with no speed limit: it ends complete.
        _secureProxy.MaxBytesPerSecondToServer = 0;
        if (await FindInViewAsync(n => n.HasPlace && n.Text == "Backup now" && n.Enabled, 20) is { } again)
        {
            await TapAtAsync(again);
        }

        var complete = await WaitScreenNodeAsync(n => n.Text.Contains("Backup complete", StringComparison.Ordinal), 300);
        run.Check(complete is not null, "R4. \"Backup now\" again: the page says \"Backup complete\"");
        await SaveScreenAsync("R4-complete");
        CheckServerHas("R4", [.. small, big]);
        await AssertNothingHeldAsync("R4 (Complete)", askTheApp: false);

        // ---- R5: the Release app has no Debug receivers (Android's own list of what the package contains) ----
        var after = await _adb.RunAsync(["shell", "dumpsys", "package", PhoneApp.PackageId], _token);
        run.Check(!after.Contains("DebugBackupReceiver", StringComparison.Ordinal) && !after.Contains("DebugMediaReceiver", StringComparison.Ordinal), "R5. Android lists no Debug receiver in the installed Release app (no DebugBackupReceiver, no DebugMediaReceiver)");

        await _app.StopAsync(_token);
        await DropAsync(big);
    }

    private async Task<int?> WaitProcessAsync()
    {
        for (var i = 0; i < 30; i++)
        {
            if (await _app.ProcessIdAsync(_token) is { } pid)
            {
                await Task.Delay(4000, _token); // the page needs a moment before its debug socket would exist
                return pid;
            }

            await Task.Delay(500, _token);
        }

        return null;
    }
}

public sealed partial class PhoneBackupAccessCheck
{
    /// <summary>What the Release app's screen says, for a failure message (the words of the first 14 elements that have any).</summary>
    private async Task<string> ScreenWordsAsync()
    {
        try
        {
            return string.Join(" | ", (await ScreenAsync()).Where(n => n.Text.Length > 0).Select(n => n.Text).Take(14));
        }
        catch (VisualCheckException ex)
        {
            return "(the screen could not be read: " + ex.Message.Split('\n')[0] + ")";
        }
    }
}

public sealed partial class PhoneBackupAccessCheck
{
    /// <summary>
    /// A real finger tap on the element with these words, then the screen must show what <paramref name="arrived"/> says within a few seconds.
    /// A tap that changes nothing is tried again (up to three times, each with a picture of the whole screen and the element's place in the log):
    /// the first tap after a keyboard or a system sheet can only close that.
    /// </summary>
    private async Task<bool> TapUntilAsync(string text, Func<ScreenNode, bool> arrived, string shot, int seconds = 25)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var node = await FindInViewAsync(Words(text), seconds)
                ?? throw new VisualCheckException($"The Release app's screen has no \"{text}\" (in {seconds} s). It shows: {await ScreenWordsAsync()}");
            _run.Note($"tap {attempt}: \"{text}\" ({node.Class}, clickable {node.Clickable}, enabled {node.Enabled}) at {node.Middle.X},{node.Middle.Y}, box {node.Left},{node.Top} to {node.Right},{node.Bottom}");
            await TapAtAsync(node);
            if (await WaitScreenNodeAsync(arrived, 6) is not null)
            {
                return true;
            }

            await SaveScreenAsync($"{shot}-tap{attempt}-did-nothing");
        }

        return false;
    }
}

public sealed partial class PhoneBackupAccessCheck
{
    private static readonly string[] TabNames = ["Photos", "Backup", "Trash", "Settings"];

    /// <summary>
    /// Finds an element and scrolls the page with a real swipe until the whole element is between the top of the page and the bottom bar
    /// (a tap on a button that is hidden under the bar would hit a tab). Null when it is not there in <paramref name="seconds"/>.
    /// </summary>
    private async Task<ScreenNode?> FindInViewAsync(Func<ScreenNode, bool> match, int seconds)
    {
        var stop = DateTime.UtcNow.AddSeconds(seconds);
        var swipes = 0;
        while (true)
        {
            IReadOnlyList<ScreenNode> screen;
            try
            {
                screen = await ScreenAsync();
            }
            catch (VisualCheckException)
            {
                await Task.Delay(700, _token);
                continue;
            }

            if (screen.FirstOrDefault(match) is { } node)
            {
                var barTop = screen.Where(n => n.HasPlace && n.Clickable && TabNames.Contains(n.Description)).Select(n => n.Top).DefaultIfEmpty(int.MaxValue).Min();
                var pageTop = screen.Where(n => n.Class.EndsWith("WebView", StringComparison.Ordinal) && n.HasPlace).Select(n => n.Top).DefaultIfEmpty(0).Max();
                if (node.Top >= pageTop && node.Bottom <= barTop)
                {
                    return node;
                }

                if (swipes++ >= 8)
                {
                    return node; // cannot get it in view: the caller taps it where it is and says what happened
                }

                // The page moves up (the finger goes up) to bring a lower element up; down to bring a higher one down.
                var (fromY, toY) = node.Bottom > barTop ? (1500, 900) : (900, 1500);
                await _adb.RunAsync(["shell", "input", "swipe", "540", fromY.ToString(CultureInfo.InvariantCulture), "540", toY.ToString(CultureInfo.InvariantCulture), "350"], _token);
                await Task.Delay(700, _token);
                continue;
            }

            if (DateTime.UtcNow >= stop)
            {
                return null;
            }

            await Task.Delay(700, _token);
        }
    }
}
