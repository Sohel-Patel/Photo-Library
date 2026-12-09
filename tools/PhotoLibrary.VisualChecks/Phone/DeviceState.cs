using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// Everything check 3.R changes on a phone or an emulator, as it was BEFORE: the screen size, the density, the text size, the way
/// up, the camera and navigation switches, Do Not Disturb and "stay awake". It is written to a small file before the first change, so
/// a check that was killed (cable pulled, computer off) can be undone by the next run (or by <c>--check 3.R-restore</c>). The pure
/// reading and the restore commands are here and are tested; <see cref="DeviceStateTool"/> talks to the phone.
/// </summary>
public sealed record DeviceState
{
    public string Serial { get; init; } = "";

    /// <summary>
    /// The size the device goes back to. Always null when the state is read from a device (<see cref="WithPhysicalDisplay"/>): "back to normal"
    /// means the PHYSICAL size, never a size that an earlier run or a person left behind (task 3.Re). The check keeps the override it found
    /// in <see cref="SizeOverrideAtStart"/> only to warn about it.
    /// </summary>
    public string? SizeOverride { get; init; }

    public string? DensityOverride { get; init; }

    /// <summary>The device's real size ("1080x2424"), for the report; empty when not read.</summary>
    public string PhysicalSize { get; init; } = "";

    public string PhysicalDensity { get; init; } = "";

    /// <summary>An override that was already set when the check started (a leftover of a run that died, or a person's own). Only for the warning.</summary>
    public string? SizeOverrideAtStart { get; init; }

    public string? DensityOverrideAtStart { get; init; }

    /// <summary>The text of <c>settings get system font_scale</c>; null when the setting does not exist ("null").</summary>
    public string? FontScale { get; init; }

    public string? AccelerometerRotation { get; init; }

    public string? UserRotation { get; init; }

    /// <summary>Camera and navigation overlays that were ON.</summary>
    public IReadOnlyList<string> EnabledOverlays { get; init; } = [];

    /// <summary>Camera and navigation overlays that exist (on or off).</summary>
    public IReadOnlyList<string> KnownOverlays { get; init; } = [];

    public string? ZenMode { get; init; }

    public string? StayOn { get; init; }

    public DateTime SavedAtUtc { get; init; }

    /// <summary>The overlays this check switches (camera shapes and navigation styles).</summary>
    public static bool IsScreenOverlay(string name) =>
        name.Contains(".display.cutout.emulation.", StringComparison.Ordinal) || name.Contains(".systemui.navbar.", StringComparison.Ordinal);

    // ---- reading what the phone says ----

    /// <summary>
    /// "Physical size: 1080x2400" and, only when a size was set, "Override size: 720x1280". Returns the override, or null when there is none.
    /// </summary>
    public static string? ParseSizeOverride(string wmSizeOutput) => ParseOverride(wmSizeOutput, "Override size");

    public static string? ParseDensityOverride(string wmDensityOutput) => ParseOverride(wmDensityOutput, "Override density");

    private static string? ParseOverride(string text, string label)
    {
        var match = Regex.Match(text, $@"{label}:\s*(\S+)");
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>
    /// This state with the display part read from <c>wm size</c> and <c>wm density</c>: the device's PHYSICAL size and density are what the
    /// check restores to, so <see cref="SizeOverride"/> and <see cref="DensityOverride"/> stay null; an override that is already set is only
    /// remembered (<see cref="SizeOverrideAtStart"/>) so the check can warn about it.
    /// </summary>
    public DeviceState WithPhysicalDisplay(string wmSizeOutput, string wmDensityOutput) => this with
    {
        SizeOverride = null,
        DensityOverride = null,
        SizeOverrideAtStart = ParseSizeOverride(wmSizeOutput),
        DensityOverrideAtStart = ParseDensityOverride(wmDensityOutput),
        PhysicalSize = Regex.Match(wmSizeOutput, @"Physical size:\s*(\S+)") is { Success: true } size ? size.Groups[1].Value : "",
        PhysicalDensity = Regex.Match(wmDensityOutput, @"Physical density:\s*(\S+)") is { Success: true } density ? density.Groups[1].Value : "",
    };

    /// <summary>The warnings for the start of a check: an override was already there, and the end will put the PHYSICAL size back, not that one.</summary>
    public IReadOnlyList<string> StartWarnings()
    {
        var warnings = new List<string>();
        if (SizeOverrideAtStart is not null)
        {
            warnings.Add($"The device already had a screen size override ({SizeOverrideAtStart}) when the check started. At the end it is set back to the physical size ({PhysicalSize}), not to that override.");
        }

        if (DensityOverrideAtStart is not null)
        {
            warnings.Add($"The device already had a density override ({DensityOverrideAtStart}) when the check started. At the end it is set back to the physical density ({PhysicalDensity}), not to that override.");
        }

        return warnings;
    }

    /// <summary>The real (physical) size in pixels from "Physical size: 1080x2400".</summary>
    public static (int Width, int Height)? ParsePhysicalSize(string wmSizeOutput)
    {
        var match = Regex.Match(wmSizeOutput, @"Physical size:\s*(\d+)x(\d+)");
        return match.Success
            ? (int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture))
            : null;
    }

    /// <summary>The answer of <c>settings get ...</c>: "null" and an empty answer both mean "the setting does not exist".</summary>
    public static string? ParseSetting(string settingsGetOutput)
    {
        var text = settingsGetOutput.Trim();
        return text.Length == 0 || text == "null" ? null : text;
    }

    /// <summary>Reads <c>cmd overlay list</c>: lines such as "[x] name" (on) and "[ ] name" (off). Only the camera and navigation overlays are returned.</summary>
    public static (IReadOnlyList<string> Known, IReadOnlyList<string> Enabled) ParseOverlays(string overlayList)
    {
        var known = new List<string>();
        var enabled = new List<string>();
        foreach (var line in overlayList.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = Regex.Match(line, @"^\[(?<on>[ xX-])\]\s+(?<name>\S+)$");
            if (!match.Success || !IsScreenOverlay(match.Groups["name"].Value))
            {
                continue;
            }

            known.Add(match.Groups["name"].Value);
            if (match.Groups["on"].Value is "x" or "X")
            {
                enabled.Add(match.Groups["name"].Value);
            }
        }

        return (known, enabled);
    }

    // ---- putting it back ----

    /// <summary>
    /// The adb commands (after "adb -s serial shell") that bring a device that looks like <paramref name="current"/> back to THIS state.
    /// Only the things that differ get a command: ColorOS refuses even a harmless <c>wm size reset</c>, so a command that is not needed is
    /// never sent. <c>wm size reset</c> only when there was no size of the person's own; a font scale that did not exist is deleted, not
    /// set to 1.0; the way up goes back to what it was.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string>> RestoreCommands(DeviceState current)
    {
        var commands = new List<IReadOnlyList<string>>();
        if (!string.Equals(SizeOverride, current.SizeOverride, StringComparison.Ordinal))
        {
            commands.Add(SizeOverride is null ? ["wm", "size", "reset"] : ["wm", "size", SizeOverride]);
        }

        if (!string.Equals(DensityOverride, current.DensityOverride, StringComparison.Ordinal))
        {
            commands.Add(DensityOverride is null ? ["wm", "density", "reset"] : ["wm", "density", DensityOverride]);
        }

        if (!string.Equals(NormalFont(FontScale), NormalFont(current.FontScale), StringComparison.Ordinal))
        {
            commands.Add(FontScale is null ? ["settings", "delete", "system", "font_scale"] : ["settings", "put", "system", "font_scale", FontScale]);
        }

        // The way up: "free" turns with the phone, "lock N" keeps one way. Both go through the window manager: ColorOS does not let adb
        // write the system settings, but it lets adb use this command.
        // "free" alone keeps the last locked way up in user_rotation, so the old way up is locked first and then freed again.
        if (AccelerometerRotation != current.AccelerometerRotation || UserRotation != current.UserRotation)
        {
            commands.Add(["cmd", "window", "user-rotation", "lock", UserRotation ?? "0"]);
            if (AccelerometerRotation == "1")
            {
                commands.Add(["cmd", "window", "user-rotation", "free"]);
            }
        }

        foreach (var overlay in KnownOverlays)
        {
            var wasOn = EnabledOverlays.Contains(overlay, StringComparer.Ordinal);
            if (wasOn != current.EnabledOverlays.Contains(overlay, StringComparer.Ordinal))
            {
                commands.Add(wasOn ? ["cmd", "overlay", "enable", overlay] : ["cmd", "overlay", "disable", overlay]);
            }
        }

        if (ZenMode != current.ZenMode)
        {
            commands.Add(["cmd", "notification", "set_dnd", ZenMode switch { "1" => "priority", "2" => "none", "3" => "alarms", _ => "off" }]);
        }

        if (StayOn is not null && StayOn != current.StayOn)
        {
            commands.Add(["settings", "put", "global", "stay_on_while_plugged_in", StayOn]);
        }

        return commands;
    }

    /// <summary>What differs between the state before and the state after a restore. Empty = the device is back as it was.</summary>
    public IReadOnlyList<string> DifferencesTo(DeviceState after)
    {
        var differences = new List<string>();
        void Compare(string what, string? was, string? now)
        {
            if (!string.Equals(was, now, StringComparison.Ordinal))
            {
                differences.Add($"{what}: was {was ?? "(none)"}, is now {now ?? "(none)"}");
            }
        }

        Compare("screen size override", SizeOverride, after.SizeOverride);
        Compare("density override", DensityOverride, after.DensityOverride);
        Compare("font scale", NormalFont(FontScale), NormalFont(after.FontScale));
        Compare("auto-rotate", AccelerometerRotation, after.AccelerometerRotation);
        Compare("rotation", UserRotation, after.UserRotation);
        Compare("camera / navigation switches", string.Join(',', EnabledOverlays.Order(StringComparer.Ordinal)), string.Join(',', after.EnabledOverlays.Order(StringComparer.Ordinal)));
        Compare("Do Not Disturb", ZenMode, after.ZenMode);
        Compare("stay awake", StayOn, after.StayOn);
        return differences;
    }

    // "1.0" and "1" are the same text size.
    private static string? NormalFont(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number.ToString("0.0#", CultureInfo.InvariantCulture)
            : value;

    // ---- the file ----

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static DeviceState? FromJson(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<DeviceState>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The file name for one device inside the folder <c>device-state</c> (a serial may have a colon or a dot in it).</summary>
    public static string FileNameFor(string serial) => Regex.Replace(serial, @"[^A-Za-z0-9_-]", "_") + ".json";
}
