namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>The end of a turn: did the screen really turn, after how many tries, and what way it stood at the end (null = not readable).</summary>
public sealed record RotationResult(bool Done, int Tries, int? Seen)
{
    public string Describe() =>
        Done ? (Tries == 1 ? "turned" : $"turned on try {Tries}") : $"did NOT turn after {Tries} tries (the screen stands at {(Seen is { } seen ? seen * 90 + " degrees" : "an unknown way")})";
}

/// <summary>The device did not allow a change (ColorOS: "Must hold permission android.permission.WRITE_SECURE_SETTINGS").</summary>
public sealed class DeviceChangeRefusedException(string message) : VisualCheckException(message);

/// <summary>
/// Reads, changes and restores the screen settings of a phone or an emulator for check 3.R. The device is ALWAYS put back: the state is
/// written to a file before the first change, restored in a <c>finally</c>, read again, and compared. The file is deleted only after a
/// restore that was checked.
/// </summary>
public sealed class DeviceStateTool(Adb adb, string stateFolder)
{
    public string StateFile => Path.Combine(stateFolder, DeviceState.FileNameFor(adb.Serial));

    /// <summary>
    /// The state to go back to, read at the START of a check: the device's PHYSICAL size and density (an override that is already set is
    /// remembered only for the warning, see <see cref="DeviceState.WithPhysicalDisplay"/>).
    /// </summary>
    public async Task<DeviceState> CaptureBaselineAsync(CancellationToken cancellationToken)
    {
        var state = await CaptureAsync(cancellationToken);
        var size = await adb.RunAsync(["shell", "wm", "size"], cancellationToken);
        var density = await adb.RunAsync(["shell", "wm", "density"], cancellationToken);
        return state.WithPhysicalDisplay(size, density);
    }

    /// <summary>The state as it is NOW (an override that is set shows as an override): used to compare with the baseline after the restore.</summary>
    public async Task<DeviceState> CaptureAsync(CancellationToken cancellationToken)
    {
        async Task<string> Shell(params string[] arguments) => await adb.RunAsync(["shell", .. arguments], cancellationToken);

        var (known, enabled) = DeviceState.ParseOverlays(await Shell("cmd", "overlay", "list"));
        return new DeviceState
        {
            Serial = adb.Serial,
            SizeOverride = DeviceState.ParseSizeOverride(await Shell("wm", "size")),
            DensityOverride = DeviceState.ParseDensityOverride(await Shell("wm", "density")),
            FontScale = DeviceState.ParseSetting(await Shell("settings", "get", "system", "font_scale")),
            AccelerometerRotation = DeviceState.ParseSetting(await Shell("settings", "get", "system", "accelerometer_rotation")),
            UserRotation = DeviceState.ParseSetting(await Shell("settings", "get", "system", "user_rotation")),
            KnownOverlays = known,
            EnabledOverlays = enabled,
            ZenMode = DeviceState.ParseSetting(await Shell("settings", "get", "global", "zen_mode")),
            StayOn = DeviceState.ParseSetting(await Shell("settings", "get", "global", "stay_on_while_plugged_in")),
            SavedAtUtc = DateTime.UtcNow,
        };
    }

    /// <summary>The file of an earlier run that did not finish its restore, or null.</summary>
    public DeviceState? ReadLeftover() =>
        File.Exists(StateFile) ? DeviceState.FromJson(File.ReadAllText(StateFile)) : null;

    /// <summary>Writes the state to disk, BEFORE the first change.</summary>
    public void Save(DeviceState state)
    {
        Directory.CreateDirectory(stateFolder);
        File.WriteAllText(StateFile, state.ToJson());
    }

    // ---- changing ----

    /// <summary>Runs one setting command. A refusal by the phone becomes a <see cref="DeviceChangeRefusedException"/>.</summary>
    private async Task ShellAsync(IReadOnlyList<string> command, CancellationToken cancellationToken)
    {
        try
        {
            var said = await adb.RunAsync(["shell", .. command], cancellationToken);
            if (said.Contains("SecurityException", StringComparison.Ordinal) || said.Contains("Exception occurred", StringComparison.Ordinal))
            {
                throw new DeviceChangeRefusedException(FirstLine(said));
            }
        }
        catch (VisualCheckException ex) when (ex is not DeviceChangeRefusedException && ex.Message.Contains("SecurityException", StringComparison.Ordinal))
        {
            throw new DeviceChangeRefusedException(FirstLine(ex.Message));
        }
    }

    private static string FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(line => line.Contains("Exception", StringComparison.Ordinal)
            || line.Contains("permission", StringComparison.OrdinalIgnoreCase)) ?? text.Trim();

    /// <summary>
    /// Makes the pretend phone: size, density, text size, then LOCKS the way up. It does not wait for the turn: while the home screen is in
    /// front (it asks for a fixed way up, <c>SCREEN_ORIENTATION_NOSENSOR</c>), Android ignores the lock. The caller starts the app and then
    /// calls <see cref="RotateAsync"/>, which waits for the real turn. Throws <see cref="DeviceChangeRefusedException"/> when the phone does
    /// not allow a change.
    /// </summary>
    public async Task ApplyAsync(PretendPhone phone, CancellationToken cancellationToken)
    {
        foreach (var command in DeviceProfiles.SettingCommands(phone))
        {
            await ShellAsync(command, cancellationToken);
        }

        await ShellAsync(["cmd", "window", "user-rotation", "lock", DeviceProfiles.RotationOf(phone).ToString(System.Globalization.CultureInfo.InvariantCulture)], cancellationToken);
    }

    /// <summary>How the screen REALLY stands now (0 = upright, 1 = on its side), or null when it cannot be read.</summary>
    public async Task<int?> CurrentRotationAsync(CancellationToken cancellationToken) =>
        ScreenInsets.CurrentRotation(await adb.RunAsync(["shell", "dumpsys", "window", "displays"], cancellationToken));

    /// <summary>
    /// Turns the screen (0 = upright, 1 = on its side) with the window manager, as the person turning the phone would, and waits until the
    /// screen really stands that way (task 3.Rc-1). The setting changes at once but the screen turns later, and in 3.Rb a turn was sometimes
    /// lost (P9L turned only on the second try, the P3 camera variants stayed on their side). So: lock, wait up to 8 s for the display's
    /// <c>mRotation</c>, and lock again, at most <paramref name="tries"/> times. Call it with the APP in front (see <see cref="ApplyAsync"/>).
    /// </summary>
    public async Task<RotationResult> RotateAsync(int rotation, CancellationToken cancellationToken, int tries = 3)
    {
        int? seen = null;
        for (var attempt = 1; attempt <= tries; attempt++)
        {
            await ShellAsync(["cmd", "window", "user-rotation", "lock", rotation.ToString(System.Globalization.CultureInfo.InvariantCulture)], cancellationToken);
            var stopAt = DateTime.UtcNow + TimeSpan.FromSeconds(8);
            while (DateTime.UtcNow < stopAt)
            {
                await Task.Delay(400, cancellationToken);
                seen = await CurrentRotationAsync(cancellationToken);
                if (seen == rotation)
                {
                    return new RotationResult(true, attempt, seen);
                }
            }
        }

        return new RotationResult(false, tries, seen);
    }

    /// <summary>Switches one camera or navigation overlay on and the others of its kind off.</summary>
    public Task EnableOverlayAsync(string overlay, CancellationToken cancellationToken) =>
        ShellAsync(["cmd", "overlay", "enable-exclusive", "--category", overlay], cancellationToken);

    // ---- putting back ----

    /// <summary>
    /// Brings the device back to <paramref name="wanted"/> (only what differs), reads it again and returns what is still different
    /// (empty = fine). Every command is tried even when one fails. <paramref name="problems"/> gets the errors of the commands.
    /// </summary>
    public async Task<IReadOnlyList<string>> RestoreAsync(DeviceState wanted, List<string> problems, CancellationToken cancellationToken)
    {
        for (var round = 0; round < 2; round++)
        {
            var current = await CaptureAsync(cancellationToken);
            foreach (var command in wanted.RestoreCommands(current))
            {
                try
                {
                    await ShellAsync(command, cancellationToken);
                }
                catch (VisualCheckException ex)
                {
                    problems.Add($"{string.Join(' ', command)}: {ex.Message.Split('\n')[0]}");
                }
            }

            await Task.Delay(1500, cancellationToken);
        }

        // The settings are back, but the screen turns a moment later: wait for it (at most 10 s), so the next step does not start on its side.
        if (int.TryParse(wanted.UserRotation, out var wantedRotation))
        {
            var stopAt = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (DateTime.UtcNow < stopAt && await CurrentRotationAsync(cancellationToken) is { } now && now != wantedRotation)
            {
                await Task.Delay(500, cancellationToken);
            }
        }

        var after = await CaptureAsync(cancellationToken);
        return wanted.DifferencesTo(after);
    }

    /// <summary>Deletes the file. Call it only after <see cref="RestoreAsync"/> found no difference.</summary>
    public void DeleteStateFile()
    {
        if (File.Exists(StateFile))
        {
            File.Delete(StateFile);
        }
    }
}
