using Microsoft.Playwright;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

// The walking half of check 3.R: for one pretend phone, open every screen of the app with real finger taps and measure it.
public sealed partial class ScreenFitCheck
{
    private const string PhotoCell = "[data-testid=cell]";

    /// <summary>
    /// One pretend phone. <paramref name="full"/> = every screen; otherwise only the short list (Connect, Photos, the viewer, Settings: used for
    /// the camera and navigation variants). <paramref name="extras"/> = also the screens that need the server off and the phone turned while the
    /// viewer is open (once per device). Returns false when the device does not let adb make this pretend phone (it is then listed as skipped).
    /// </summary>
    private async Task<bool> RunProfileAsync(PretendPhone profile, bool full, bool extras, string? overlay = null, string? variant = null)
    {
        var run = _run;
        var label = variant is null ? profile.Name : $"{profile.Name}+{variant}";
        _stepNumber++;
        var progress = $"pretend phone {_stepNumber} of {_stepCount}, {_runClock.Elapsed.TotalMinutes:0.0} min so far";
        run.Note($"==== {profile.Describe()}{(variant is null ? "" : " + " + variant)} on {_deviceName} ({progress}) ====");
        Console.WriteLine($"PROGRESS {label}: {progress}");

        // Back to the device as it was when the check started its work (without touching the real baseline), then the pretend phone.
        var problems = new List<string>();
        await _app.StopAsync(_token);
        await _d.CloseViewAsync();
        var leftover = await _tool.RestoreAsync(_working, problems, _token);
        if (leftover.Count > 0)
        {
            run.Note($"warning: before {label} the device was not fully back to its working state: {string.Join("; ", leftover)}");
        }

        StartProfile(label);
        try
        {
            // The camera / navigation switch FIRST and then the size and the way up (task 3.Rc-1): a switch makes Android lay out the screen
            // again (a navigation switch restarts the system bars), and in 3.Rb a turn made before it was lost.
            if (overlay is not null)
            {
                await _tool.EnableOverlayAsync(overlay, _token);
                await Task.Delay(4000, _token);
            }

            await _tool.ApplyAsync(profile, _token);
        }
        catch (DeviceChangeRefusedException ex)
        {
            var text = $"{profile.Describe()}{(variant is null ? "" : " + " + variant)}: not made on {_deviceName}, the device refuses the change ({ex.Message})";
            _report.Skipped(text);
            run.Skip(text);
            return false;
        }

        await Task.Delay(2500, _token);

        try
        {
            // The first start after ANY change of the screen (size, density, text size, camera, navigation) gets the long wait: in 3.Rc-1 the
            // emulator also needed more than 20 s after a plain size change (P7).
            if (!await LoggedOutScreensAsync(profile, full, afterSwitch: overlay is not null || profile.ChangesSettings))
            {
                return false;
            }

            await LoggedInScreensAsync(profile, full, extras);
        }
        catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or TimeoutException)
        {
            // One pretend phone that goes wrong (the app does not start, the page does not answer) is a finding; the next one still runs.
            CouldNotReach("this pretend phone", ex.Message.Split('\n')[0]);
            return false;
        }
        finally
        {
            await _d.CloseViewAsync();
        }

        return true;
    }

    private async Task RunVariantAsync(string variantName, string overlay)
    {
        foreach (var profile in new[] { DeviceProfiles.P3, DeviceProfiles.P7 })
        {
            _token.ThrowIfCancellationRequested();
            await RunProfileAsync(profile, full: false, extras: false, overlay, variantName);
        }
    }

    /// <summary>
    /// Starts the app for the first screen of a pretend phone. Right after a change of the screen (size, density, camera, navigation) the
    /// emulator is busy for a while (in 3.Rb the 10 s connect limit ended the whole run), so then it may take up to 2 minutes, and a progress line is printed every 15 s
    /// so a person can see it is waiting, not stuck (task 3.Rc-1).
    /// </summary>
    private async Task StartForProfileAsync(bool afterSwitch)
    {
        if (!afterSwitch)
        {
            await _d.StartAppAsync();
            return;
        }

        var limit = TimeSpan.FromMinutes(2);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using var stopProgress = new CancellationTokenSource();
        var progress = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(15), stopProgress.Token);
                    Console.WriteLine($"PROGRESS {_profileName}: waiting for the app to start after the screen change, {clock.Elapsed.TotalSeconds:0} s of at most {limit.TotalSeconds * 2:0} s");
                }
            }
            catch (OperationCanceledException)
            {
                // the app is there (or the wait is over)
            }
        });

        try
        {
            await _d.StartAppAsync(limit);
        }
        finally
        {
            await stopProgress.CancelAsync();
            await progress;
        }

        _run.Note($"{_profileName}: the app started {clock.Elapsed.TotalSeconds:0} s after the screen change");
    }

    // =====================================================================================================================
    // logged out: Connect and Login
    // =====================================================================================================================

    /// <summary>Connect and Login. False when this pretend phone must not be measured further (the page is not the size or the way up it should be).</summary>
    private async Task<bool> LoggedOutScreensAsync(PretendPhone profile, bool full, bool afterSwitch)
    {
        await _d.StopAndClearAsync();
        await StartForProfileAsync(afterSwitch);
        if (!await ReachAsync("connect-first-start", () => _d.WaitAsync("connect-title", afterSwitch ? 60 : 20)))
        {
            return true;
        }

        if (!await StandsTheRightWayAsync(profile, "turn") || !await CheckPretendPhoneAsync(profile))
        {
            return false;
        }

        // Right after the app starts, Android still re-tints the gesture pill / bar icons for a moment (the first frame): wait until it has settled.
        await Task.Delay(TimeSpan.FromSeconds(4), _token);
        await MeasureAsync("connect-first-start");
        if (!full)
        {
            return true;
        }

        // Connect with an error message.
        await ReachAsync("connect-error", async () =>
        {
            await _d.TypeAsync("[data-testid=server-address]", "not a server");
            await _d.TapAsync("[data-testid=connect-button]");
            return await _d.WaitAsync("connect-error");
        });
        await MeasureAsync("connect-error");

        // Connect with the keyboard open.
        await ReachAsync("connect-keyboard", async () =>
        {
            await _d.TapAsync("[data-testid=server-address]");
            return await WaitKeyboardAsync();
        });
        await MeasureAsync("connect-keyboard", keyboard: true);
        await CloseKeyboardAsync();

        // Login.
        var onLogin = await ReachAsync("login", async () =>
        {
            await _d.TypeAsync("[data-testid=server-address]", $"127.0.0.1:{_phonePortA}");
            await _d.TapAsync("[data-testid=connect-button]");
            return await _d.WaitAsync("server-name");
        });
        if (!onLogin)
        {
            return true;
        }

        await PageProbeScript.ScrollToTopAsync(_d.Page);
        await MeasureAsync("login");

        await ReachAsync("login-error", async () =>
        {
            await _d.TapAsync("form.login-form button[type=submit]");
            return await _d.WaitConditionAsync("document.querySelector('.login-form [role=alert]') !== null");
        });
        await MeasureAsync("login-error");

        await ReachAsync("login-keyboard", async () =>
        {
            await _d.TapAsync("#login-user-name");
            return await WaitKeyboardAsync();
        });
        await MeasureAsync("login-keyboard", keyboard: true);
        await CloseKeyboardAsync();
        return true;
    }

    private async Task<bool> WaitKeyboardAsync()
    {
        for (var i = 0; i < 12; i++)
        {
            await Task.Delay(400, _token);
            if (await _app.KeyboardShownAsync(_token))
            {
                await Task.Delay(600, _token);
                return true;
            }
        }

        return false;
    }

    // Back on a closed keyboard would act on the app, so only when it is open.
    private async Task CloseKeyboardAsync()
    {
        if (await _app.KeyboardShownAsync(_token))
        {
            await _app.PressKeysAsync(["KEYCODE_BACK"], _token);
            await Task.Delay(700, _token);
        }
    }

    // =====================================================================================================================
    // logged in: Photos, the viewer, Trash, Settings and the questions
    // =====================================================================================================================

    private async Task StartLoggedInAsync()
    {
        await PutLoginBackAsync();
        // 60 s, not 20: a busy emulator after a camera switch needed more for this second start too (3.Rc-1, P3 + camera-tall).
        await _d.StartAppAsync(TimeSpan.FromSeconds(60));
    }

    private Task<bool> WaitPicturesAsync() =>
        _d.WaitConditionAsync(
            "(() => { const imgs = [...document.querySelectorAll('.timeline-grid img, [data-testid=timeline] img')]; return imgs.length >= 3 && imgs.slice(0, 8).every(i => i.complete && i.naturalWidth > 0); })()",
            TimeSpan.FromSeconds(30));

    private async Task LoggedInScreensAsync(PretendPhone profile, bool full, bool extras)
    {
        await StartLoggedInAsync();
        if (!await ReachAsync("photos-top", async () => await _d.WaitAsync("tab-photos", 30)
            && await _d.WaitConditionAsync("document.querySelectorAll('[data-testid=cell]').length > 0", TimeSpan.FromSeconds(40))))
        {
            return;
        }

        // The app was started again (with the saved login): the screen must still stand the right way before anything is measured.
        if (!await StandsTheRightWayAsync(profile, "turn-after-login"))
        {
            return;
        }

        await WaitPicturesAsync();
        if (_onlyKeyBox)
        {
            await KeyChangedScreensAsync();
            return;
        }

        await MeasureAsync("photos-top");

        if (!full)
        {
            await SelectionScreensAsync(full: false);
            await ViewerScreensAsync(full: false);
            await BackupScreensAsync(full: false);
            await ReachAsync("settings", () => _d.OpenTabAsync("settings"));
            await MeasureWithEndAsync("settings");
            await KeyChangedScreensAsync();
            return;
        }

        await PageProbeScript.ScrollToEndAsync(_d.Page);
        await WaitPicturesAsync();
        await MeasureAsync("photos-end");
        await SelectionScreensAsync(full: true);

        await ViewerScreensAsync(full: true);
        await VideoViewerAsync();
        await TrashScreensAsync();
        await BackupScreensAsync(full: true);
        await SettingsScreensAsync();

        if (extras)
        {
            await TurnWhileViewerOpenAsync();
            await ServerOffScreensAsync();
        }

        await KeyChangedScreensAsync(); // last: it starts the app again with another saved key
    }

    // ---- the viewer on the photo with the very long file name (the last cell: the oldest month) ----

    /// <summary>Proof of the wait below (gate section 0): <c>PL_CHECK_3R_HOLD_LIST=1</c> makes the page find no photo for 8 seconds.</summary>
    public const string HoldListVariable = "PL_CHECK_3R_HOLD_LIST";

    /// <summary>The page answers "no photo cell" for a while, then the truth again: the list as it is before it has drawn.</summary>
    public const string HoldListScript =
        "() => { const real = Document.prototype.querySelectorAll; const until = Date.now() + 8000; "
        + "document.querySelectorAll = selector => real.call(document, Date.now() < until && selector === '[data-testid=cell]' ? '[data-check-none]' : selector); }";

    private async Task<bool> OpenLastPhotoAsync()
    {
        await _d.OpenTabAsync("photos");
        if (Environment.GetEnvironmentVariable(HoldListVariable) == "1")
        {
            _run.Note("the photo list is held back on purpose for 8 s");
            await _d.Page.EvaluateAsync(HoldListScript);
        }

        await WaitForDrawnPhotosAsync();
        await PageProbeScript.ScrollToEndAsync(_d.Page);
        await WaitForDrawnPhotosAsync();
        await _d.Page.EvaluateAsync("() => { const all = document.querySelectorAll('[data-testid=cell]'); all[all.length - 1].setAttribute('data-check-target', '1'); }");
        await _d.TapAsync("[data-check-target]");
        return await _d.WaitAsync("viewer", 10)
            && await _d.WaitConditionAsync("document.querySelector('[data-testid=viewer-preview].loaded') !== null", TimeSpan.FromSeconds(20));
    }

    /// <summary>The list draws after the tab is shown: the last photo is looked for only when at least one is there.</summary>
    private async Task WaitForDrawnPhotosAsync()
    {
        if (!await _d.WaitConditionAsync("document.querySelectorAll('[data-testid=cell]').length > 0", TimeSpan.FromSeconds(40)))
        {
            throw new VisualCheckException("the photo list drew no photo within 40 s, so there is no last photo to open");
        }
    }

    private async Task CloseViewerAsync()
    {
        if (await _d.ExistsAsync("viewer"))
        {
            await _d.TapAsync("[data-testid=viewer-close]");
            await _d.WaitConditionAsync("document.querySelector('[data-testid=viewer]') === null", TimeSpan.FromSeconds(8));
        }
    }

    private async Task ViewerScreensAsync(bool full)
    {
        if (!await ReachAsync("viewer-photo", OpenLastPhotoAsync))
        {
            return;
        }

        await MeasureAsync("viewer-photo");

        // The bar hidden by a tap on the picture, and shown again.
        await ReachAsync("viewer-bar-hidden", async () =>
        {
            await _d.TapAsync("[data-testid=viewer-zoom]");
            return await _d.WaitConditionAsync("document.querySelector('[data-testid=viewer]').dataset.controlsHidden === 'true'", TimeSpan.FromSeconds(5));
        });
        await MeasureAsync("viewer-bar-hidden");
        await ReachAsync("viewer-bar-shown-again", async () =>
        {
            await _d.TapAsync("[data-testid=viewer-zoom]");
            return await _d.WaitConditionAsync("document.querySelector('[data-testid=viewer]').dataset.controlsHidden === 'false'", TimeSpan.FromSeconds(5));
        });

        if (full)
        {
            // Zoomed in with a real double tap.
            await ReachAsync("viewer-zoomed", async () =>
            {
                var middle = await _d.Page.EvaluateAsync<double[]>("() => { const r = document.querySelector('[data-testid=viewer-zoom]').getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; }");
                await _d.TwoTapsPointAsync(middle[0], middle[1]);
                await Task.Delay(1500, _token);
                return true;
            });
            await MeasureAsync("viewer-zoomed");
            await ReachAsync("viewer-zoomed-out", async () =>
            {
                var middle = await _d.Page.EvaluateAsync<double[]>("() => { const r = document.querySelector('[data-testid=viewer-zoom]').getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; }");
                await _d.TwoTapsPointAsync(middle[0], middle[1]);
                await Task.Delay(1200, _token);
                return true;
            });

            // The Download message (the file name is very long).
            await ReachAsync("viewer-download-message", async () =>
            {
                await _d.TapAsync("[data-testid=viewer-download]");
                return await _d.WaitAsync("download-message", 15);
            });
            await MeasureAsync("viewer-download-message");

            // The question "Move to trash?".
            await ReachAsync("question-move-to-trash", async () =>
            {
                await _d.TapAsync("[data-testid=viewer-delete]");
                return await _d.WaitAsync("confirm-dialog", 8);
            });
            await MeasureAsync("question-move-to-trash");
            await ReachAsync("question-move-to-trash-cancel", async () =>
            {
                await _d.TapAsync("[data-testid=confirm-cancel]");
                return await _d.WaitConditionAsync("document.querySelector('[data-testid=confirm-dialog]') === null", TimeSpan.FromSeconds(8));
            });
        }

        await ReachAsync("viewer-close", async () =>
        {
            await CloseViewerAsync();
            return await _d.WaitAsync("timeline", 8);
        });
    }

    private async Task VideoViewerAsync()
    {
        if (_library is null || !_library.HasVideo)
        {
            return;
        }

        await ReachAsync("viewer-video", async () =>
        {
            await _d.OpenTabAsync("photos");
            await PageProbeScript.ScrollToTopAsync(_d.Page);
            await _d.TapAsync("[data-testid=cell-video-poster], [data-testid=cell-video]");
            return await _d.WaitAsync("viewer-video", 10);
        });
        await Task.Delay(1200, _token);
        await MeasureAsync("viewer-video");
        await ReachAsync("viewer-video-close", async () =>
        {
            await CloseViewerAsync();
            return await _d.WaitAsync("timeline", 8);
        });
    }

    // ---- Trash ----

    private async Task TrashScreensAsync()
    {
        if (_library is null)
        {
            return;
        }

        if (!await ReachAsync("trash-top", async () => await _d.OpenTabAsync("trash") && await _d.WaitAsync("trash-grid", 20)))
        {
            return;
        }

        await WaitPicturesAsync();
        await MeasureAsync("trash-top");
        await PageProbeScript.ScrollToEndAsync(_d.Page);
        await MeasureAsync("trash-end");

        await ReachAsync("question-delete-forever", async () =>
        {
            await _d.TapAsync("[data-testid=trash-delete-forever]");
            return await _d.WaitAsync("confirm-dialog", 8);
        });
        await MeasureAsync("question-delete-forever");
        await CancelQuestionAsync("question-delete-forever-cancel");

        await ReachAsync("question-empty-trash", async () =>
        {
            await _d.TapAsync("[data-testid=trash-empty]");
            return await _d.WaitAsync("confirm-dialog", 8);
        });
        await MeasureAsync("question-empty-trash");
        await CancelQuestionAsync("question-empty-trash-cancel");

        // The empty Trash page: bring the items back through the server, look, and put them in the trash again.
        await ReachAsync("trash-empty", async () =>
        {
            await _library.EmptyTrashByRestoringAsync();
            await _d.OpenTabAsync("photos");
            await _d.OpenTabAsync("trash");
            return await _d.WaitAsync("trash-is-empty", 15);
        });
        await MeasureAsync("trash-empty");
        await _library.FillTrashAsync();
    }

    private async Task CancelQuestionAsync(string screen) =>
        await ReachAsync(screen, async () =>
        {
            await _d.TapAsync("[data-testid=confirm-cancel]");
            return await _d.WaitConditionAsync("document.querySelector('[data-testid=confirm-dialog]') === null", TimeSpan.FromSeconds(8));
        });

    // ---- Settings and "Connect to a different server?" ----

    private async Task SettingsScreensAsync()
    {
        if (!await ReachAsync("settings", () => _d.OpenTabAsync("settings")))
        {
            return;
        }

        await _d.WaitAsync("home-user", 10);
        await StorageScreensAsync();
    }

    // "Your storage" (task 5.5) in each of its states. "settings" is the one with the most text that a person will see often.
    private async Task StorageScreensAsync()
    {
        (string Screen, Func<long, long?> Limit, string Shown)[] states =
        [
            ("settings", used => (long)(used / 0.92), "document.querySelector('[data-testid=home-storage-warning]')?.textContent.includes('almost')"),
            ("settings-storage-full", used => used, "document.querySelector('[data-testid=home-storage-warning]')?.textContent.includes('is full')"),
            ("settings-storage-server", _ => 1L << 50, "document.querySelector('[data-testid=home-storage-server]') !== null"),
            ("settings-storage-limit", used => used * 2, "document.querySelector('[data-testid=home-storage-bar]')?.getAttribute('aria-valuenow') === '50'"),
            ("settings-storage-no-limit", _ => null, "document.querySelector('[data-testid=home-storage-no-limit]') !== null"),
        ];
        foreach (var (screen, limit, shown) in states)
        {
            await _library!.SetMemberLimitAsync(limit, _token);
            if (await ReachAsync(screen, async () =>
                {
                    await _d.TapAsync("[data-testid=home-try-again]");
                    return await _d.WaitConditionAsync(shown, TimeSpan.FromSeconds(15));
                }))
            {
                await MeasureWithEndAsync(screen);
            }
        }

        await ReachAsync("connect-from-settings", async () =>
        {
            await _d.TapAsync("[data-testid=change-server]");
            return await _d.WaitAsync("connect-title", 10);
        });
        await MeasureAsync("connect-from-settings");

        await ReachAsync("question-different-server", async () =>
        {
            await _d.TypeAsync("[data-testid=server-address]", $"127.0.0.1:{_phonePortB}");
            await _d.TapAsync("[data-testid=connect-button]");
            return await _d.WaitAsync("confirm-dialog", 15);
        });
        await MeasureAsync("question-different-server");
        await CancelQuestionAsync("question-different-server-cancel");
        await ReachAsync("settings-again", async () =>
        {
            await _d.TapAsync("[data-testid=connect-cancel]");
            // Cancel goes back to Photos (not Settings): open the Settings tab again.
            return await _d.WaitAsync("tab-settings", 15) && await _d.OpenTabAsync("settings") && await _d.WaitAsync("home-user", 15);
        });
    }

    // =====================================================================================================================
    // once per device
    // =====================================================================================================================

    /// <summary>A real phone turns while the app runs: open the viewer, turn the screen on its side and back, and look each time.</summary>
    private async Task TurnWhileViewerOpenAsync()
    {
        if (!await ReachAsync("viewer-before-turn", OpenLastPhotoAsync))
        {
            return;
        }

        var turned = await ReachAsync("viewer-turned-sideways", () => TurnAndWaitAsync(1));
        if (turned)
        {
            await MeasureAsync("viewer-turned-sideways");
        }

        var back = await ReachAsync("viewer-turned-back", () => TurnAndWaitAsync(0));
        if (back)
        {
            await MeasureAsync("viewer-turned-back");
        }

        await ReachAsync("viewer-close-after-turn", async () =>
        {
            await CloseViewerAsync();
            return await _d.WaitAsync("timeline", 8);
        });
    }

    /// <summary>
    /// Turns the screen while the app runs and waits until the screen REALLY turned and the page has the new shape (on its side = wider than
    /// high). Throws with the reason when it did not, so the step is a finding and nothing is measured on the wrong screen.
    /// </summary>
    private async Task<bool> TurnAndWaitAsync(int rotation)
    {
        if (await TurnWithAppInFrontAsync(rotation) is { } problem)
        {
            throw new VisualCheckException(problem);
        }

        await Task.Delay(1500, _token);
        return await _d.ExistsAsync("viewer");
    }

    /// <summary>
    /// With the APP in front: locks the way up, waits for the display's real rotation (up to 3 tries) and for the page to take that shape.
    /// Null = done; otherwise the reason in words. The lock is ignored while the home screen is in front, so this runs after the app started.
    /// </summary>
    private async Task<string?> TurnWithAppInFrontAsync(int rotation)
    {
        var turned = await _tool.RotateAsync(rotation, _token);
        _run.Note($"{_profileName}: the screen {turned.Describe()} ({(rotation % 2 == 1 ? "on its side" : "upright")} wanted)");
        if (!turned.Done)
        {
            return $"the screen {turned.Describe()}";
        }

        var shape = rotation % 2 == 1 ? "window.innerWidth > window.innerHeight" : "window.innerWidth < window.innerHeight";
        return await _d.WaitConditionAsync(shape, TimeSpan.FromSeconds(10))
            ? null
            : $"the screen turned, but the page did not take the new shape within 10 s ({shape} is false)";
    }

    /// <summary>Right after the app started for a pretend phone: the screen must stand its way. False = a finding, nothing is measured.</summary>
    private async Task<bool> StandsTheRightWayAsync(PretendPhone profile, string screen)
    {
        if (await TurnWithAppInFrontAsync(DeviceProfiles.RotationOf(profile)) is not { } problem)
        {
            return true;
        }

        CouldNotReach(screen, problem + "; this pretend phone is not measured further");
        return false;
    }

    /// <summary>The server is stopped: the calm box and the "Server is off · last seen" chip on Photos, Trash and Settings. Then it comes back.</summary>
    private async Task ServerOffScreensAsync()
    {
        if (_library is null)
        {
            return;
        }

        await _library.Server.StopKeepingCopyAsync();
        var off = await ReachAsync("photos-server-off", async () =>
            await _d.WaitConditionAsync("document.querySelector('[data-testid=server-chip]')?.dataset.status === 'off'", TimeSpan.FromSeconds(45)));
        if (off)
        {
            await _d.OpenTabAsync("photos");
            await MeasureAsync("photos-server-off");
            await ReachAsync("trash-server-off", async () =>
            {
                await _d.OpenTabAsync("trash");
                return await _d.WaitAsync("server-off-box", 15);
            });
            await MeasureAsync("trash-server-off");
            await ReachAsync("settings-server-off", () => _d.OpenTabAsync("settings"));
            await MeasureAsync("settings-server-off");
        }

        // Back on: a new server process on the same library (same ServerId), the same phone address.
        var address = await _library.RestartServerAsync(_repoRoot);
        await _d.LinkAsync(_phonePortA, address.Port);
        await ReachAsync("server-back-on", async () =>
            await _d.WaitConditionAsync("document.querySelector('[data-testid=server-chip]')?.dataset.status === 'on'", TimeSpan.FromSeconds(45)));
    }
}
