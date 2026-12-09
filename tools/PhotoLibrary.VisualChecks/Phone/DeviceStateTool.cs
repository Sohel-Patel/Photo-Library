namespace PhotoLibrary.VisualChecks.Phone;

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

    /// <summary>Makes the pretend phone: size, density, text size, then the way up. Throws <see cref="DeviceChangeRefusedException"/> when the phone does not allow it.</summary>
    public async Task ApplyAsync(PretendPhone phone, CancellationToken cancellationToken)
    {
        foreach (var command in DeviceProfiles.SettingCommands(phone))
        {
            await ShellAsync(command, cancellationToken);
        }

        await RotateAsync(DeviceProfiles.RotationOf(phone), cancellationToken);
    }

    /// <summary>Turns the screen (0 = upright, 1 = on its side) with the window manager, as the person turning the phone would.</summary>
    public Task RotateAsync(int rotation, CancellationToken cancellationToken) =>
        ShellAsync(["cmd", "window", "user-rotation", "lock", rotation.ToString(System.Globalization.CultureInfo.InvariantCulture)], cancellationToken);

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
