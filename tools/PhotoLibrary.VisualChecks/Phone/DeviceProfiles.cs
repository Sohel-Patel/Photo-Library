using System.Globalization;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// One "pretend phone" of check 3.R: a screen size, a density, a text size and a way up. Only the numbers and the adb commands are here
/// (plain C#, tested without a phone); the check runs them.
/// </summary>
/// <param name="Name">P0, P1, ... (the names of the plan, docs/tasks/3.R-every-screen.md).</param>
/// <param name="Label">What it stands for, in words.</param>
/// <param name="Width">Pixels across with the phone upright (<c>wm size</c>); null = leave the device's real size alone.</param>
/// <param name="Height">Pixels down with the phone upright; null = leave it alone.</param>
/// <param name="Density">Dots per inch (<c>wm density</c>); null = leave it alone.</param>
/// <param name="FontScale">Android's text size factor (1.0 = normal); null = leave it alone (the device's own).</param>
/// <param name="Landscape">The phone lies on its side (the screen is turned by 90 degrees).</param>
public sealed record PretendPhone(string Name, string Label, int? Width, int? Height, int? Density, double? FontScale, bool Landscape)
{
    /// <summary>True when the profile changes nothing but maybe the way up: it needs no write access to the phone's settings.</summary>
    public bool ChangesSettings => Width is not null || Height is not null || Density is not null || FontScale is not null;

    /// <summary>The size in CSS pixels ("dp") the page should see, or null for the device as it is (the page tells).</summary>
    public (int Width, int Height)? Dp
    {
        get
        {
            if (Width is not { } width || Height is not { } height || Density is not { } density)
            {
                return null;
            }

            var across = (int)Math.Round(width * 160.0 / density);
            var down = (int)Math.Round(height * 160.0 / density);
            return Landscape ? (down, across) : (across, down);
        }
    }

    /// <summary>Short text for the report, for example "P1: Very small (320 x 569 dp, text 1.0)".</summary>
    public string Describe() =>
        Dp is { } dp
            ? string.Create(CultureInfo.InvariantCulture, $"{Name}: {Label} ({dp.Width} x {dp.Height} dp, text {FontScale ?? 1.0:0.0})")
            : $"{Name}: {Label}";
}

/// <summary>The pretend phones of the plan, the commands that make them, and which ones a device runs.</summary>
public static class DeviceProfiles
{
    public static readonly PretendPhone P0 = new("P0", "The device as it is", null, null, null, null, false);
    public static readonly PretendPhone P0Landscape = new("P0L", "The device as it is, on its side", null, null, null, null, true);
    public static readonly PretendPhone P1 = new("P1", "Very small", 720, 1280, 360, 1.0, false);
    public static readonly PretendPhone P2 = new("P2", "Very small, big text", 720, 1280, 360, 1.3, false);
    public static readonly PretendPhone P3 = new("P3", "Common", 720, 1600, 320, 1.0, false);
    public static readonly PretendPhone P4 = new("P4", "Common, biggest text", 1080, 2400, 480, 2.0, false);
    public static readonly PretendPhone P5 = new("P5", "Display size: large", 1080, 2400, 540, 1.0, false);
    public static readonly PretendPhone P6 = new("P6", "Big phone", 1440, 3120, 560, 1.0, false);
    public static readonly PretendPhone P7 = new("P7", "Common, on its side", 720, 1600, 320, 1.0, true);
    public static readonly PretendPhone P8 = new("P8", "Very small, big text, on its side", 720, 1280, 360, 1.3, true);
    public static readonly PretendPhone P9 = new("P9", "Small tablet, upright", 1200, 1920, 320, 1.0, false);
    public static readonly PretendPhone P9Landscape = new("P9L", "Small tablet, on its side", 1200, 1920, 320, 1.0, true);
    public static readonly PretendPhone P10 = new("P10", "Big tablet, upright", 1600, 2560, 320, 1.0, false);
    public static readonly PretendPhone P10Landscape = new("P10L", "Big tablet, on its side", 1600, 2560, 320, 1.0, true);

    /// <summary>The emulator runs the whole list (the plan's decision Q4).</summary>
    public static IReadOnlyList<PretendPhone> EmulatorList { get; } =
        [P0, P1, P2, P3, P4, P5, P6, P7, P8, P9, P9Landscape, P10, P10Landscape];

    /// <summary>
    /// The real phone runs the short list (decision Q4): P0, P1, P2, P4, P7, P9, plus its own way up. A phone that refuses to change
    /// its size, density or text size (the Oppo / ColorOS) can run only the profiles that need no change: P0 and its own landscape
    /// (the Oppo's real landscape is 800 x 360 dp, the same screen as P7).
    /// </summary>
    public static IReadOnlyList<PretendPhone> PhoneList { get; } = [P0, P0Landscape, P1, P2, P4, P7, P9];

    /// <summary>Only the profiles named in a list such as "P1,P7" (the variable PL_CHECK_3R_PROFILES); an empty text keeps them all.</summary>
    public static IReadOnlyList<PretendPhone> Only(IReadOnlyList<PretendPhone> all, string? names)
    {
        if (string.IsNullOrWhiteSpace(names))
        {
            return all;
        }

        var wanted = names.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return all.Where(phone => wanted.Contains(phone.Name, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>
    /// True when the emulator's camera and navigation variants should run: always with no list, and with a list only when it holds the
    /// word "variants" (for example "P7,P8,variants", to split a long emulator run in two parts).
    /// </summary>
    public static bool WantsVariants(string? names) =>
        string.IsNullOrWhiteSpace(names)
        || names.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains("variants", StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The camera / navigation variants to run: all of them with no list or with the word "variants" in it; otherwise only the ones named
    /// (for example "camera-double,nav-gestures": task 3.Rc-1 runs only the four that did not run in 3.Rb).
    /// </summary>
    public static IReadOnlyList<(string Name, string Overlay, bool Navigation)> VariantsWanted(string? names)
    {
        if (WantsVariants(names))
        {
            return EmulatorVariants;
        }

        var wanted = names!.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return EmulatorVariants.Where(variant => wanted.Contains(variant.Name, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>The way up for <c>cmd window user-rotation lock N</c>: 0 = upright, 1 = turned 90 degrees (on its side).</summary>
    public static int RotationOf(PretendPhone phone) => phone.Landscape ? 1 : 0;

    /// <summary>The adb commands (each one a list of arguments after "adb -s serial shell") that make this profile. Rotation is NOT here: it is set separately.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> SettingCommands(PretendPhone phone)
    {
        var commands = new List<IReadOnlyList<string>>();
        if (phone.Width is { } width && phone.Height is { } height)
        {
            commands.Add(["wm", "size", string.Create(CultureInfo.InvariantCulture, $"{width}x{height}")]);
        }

        if (phone.Density is { } density)
        {
            commands.Add(["wm", "density", density.ToString(CultureInfo.InvariantCulture)]);
        }

        if (phone.FontScale is { } scale)
        {
            commands.Add(["settings", "put", "system", "font_scale", scale.ToString("0.0#", CultureInfo.InvariantCulture)]);
        }

        return commands;
    }

    /// <summary>The camera shapes and navigation styles an emulator can pretend (the plan: each with P3 and P7). Overlay names are Android's own.</summary>
    public static IReadOnlyList<(string Name, string Overlay, bool Navigation)> EmulatorVariants { get; } =
    [
        ("camera-hole", "com.android.internal.display.cutout.emulation.hole", false),
        ("camera-corner", "com.android.internal.display.cutout.emulation.corner", false),
        ("camera-double", "com.android.internal.display.cutout.emulation.double", false),
        ("camera-tall", "com.android.internal.display.cutout.emulation.tall", false),
        ("nav-3-buttons", "com.android.internal.systemui.navbar.threebutton", true),
        ("nav-gestures", "com.android.internal.systemui.navbar.gestural", true),
    ];
}
