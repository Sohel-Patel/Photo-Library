namespace PhotoLibrary.Backup.App;

/// <summary>
/// How the Android readings (task 3.8c) become the three simple facts the backup rules use: which kind of network, the battery
/// percent, and "is it charging". Plain C#, so it is tested on the PC; the Android code only reads the raw numbers and hands them in.
/// </summary>
public static class DeviceConditionRules
{
    /// <summary>
    /// No network that can reach the internet = <see cref="NetworkKind.None"/>; a network that is "not metered" = <see cref="NetworkKind.Unmetered"/>
    /// (Wi-Fi at home; owner answer 5); anything else (mobile data, a phone's hotspot marked as metered) = <see cref="NetworkKind.Metered"/>.
    /// </summary>
    public static NetworkKind NetworkFrom(bool hasNetwork, bool canReachInternet, bool isNotMetered)
    {
        if (!hasNetwork || !canReachInternet)
        {
            return NetworkKind.None;
        }

        return isNotMetered ? NetworkKind.Unmetered : NetworkKind.Metered;
    }

    /// <summary>The battery percent from Android's level and scale (null when the phone does not say, or says nonsense).</summary>
    public static int? BatteryPercentFrom(int level, int scale)
    {
        if (level < 0 || scale <= 0)
        {
            return null;
        }

        return Math.Clamp((int)Math.Round(100.0 * level / scale), 0, 100);
    }

    /// <summary>
    /// Charging (or full on the charger) from Android's battery status: 2 = charging, 5 = full. "Full" counts, because a phone that is
    /// full and still plugged in must not be called "not charging".
    /// </summary>
    public static bool IsCharging(int status) => status is 2 or 5;

    /// <summary>
    /// Should the notification be redrawn now? At most once a second (Android drops notifications that come faster), but always when
    /// the words changed their kind (a final "force"), and never twice with the same words.
    /// </summary>
    public static bool ShouldUpdateNotification(TimeSpan sinceLast, bool sameWords, bool force) =>
        force || (!sameWords && sinceLast >= NotificationMinGap);

    /// <summary>The shortest time between two redraws of the backup notification.</summary>
    public static readonly TimeSpan NotificationMinGap = TimeSpan.FromSeconds(1);
}

/// <summary>
/// The steps that let the app work in the background, in the words of the phone's maker (task 5.3e). No app can switch this itself.
/// </summary>
public static class BackgroundSteps
{
    public const string NeverForceStop = "Do not use \"Force stop\" on PhotoLibrary: the automatic backup then stops until you open the app.";

    /// <param name="manufacturer">Android's own name for the maker: "samsung", "OPPO", "realme", "OnePlus", "Google"...</param>
    public static IReadOnlyList<string> For(string? manufacturer) => (manufacturer ?? "").Trim().ToUpperInvariant() switch
    {
        "SAMSUNG" =>
        [
            "Open Settings, then Battery, then \"Background usage limits\".",
            "Tap \"Never sleeping apps\" and add PhotoLibrary.",
            NeverForceStop,
        ],
        "OPPO" or "REALME" or "ONEPLUS" =>
        [
            "Tap \"Open battery settings\" below, then \"Battery usage\".",
            "Turn on \"Allow background activity\" and \"Allow auto-launch\".",
            NeverForceStop,
        ],
        _ =>
        [
            "Tap \"Open battery settings\" below, then look for \"Battery\".",
            "Choose \"Unrestricted\" or \"Don't optimise\", if your phone has it.",
            NeverForceStop,
        ],
    };
}

/// <summary>Where the battery help card (shown only after a backup the phone stopped, owner answer 3) sends the person.</summary>
public enum BatteryHelpTarget
{
    /// <summary>The app's own page in the Settings app ("App info"): from there "Battery usage" is one tap away on every phone.</summary>
    AppInfo,

    /// <summary>Android's list of apps and their battery optimisation (a list to look at; the app never asks to be taken off it by itself).</summary>
    BatteryOptimisationList,
}

/// <summary>The links of the battery help card, in the order they are tried. The first one that opens wins.</summary>
public static class BatteryHelpLinks
{
    public static IReadOnlyList<BatteryHelpTarget> Order { get; } = [BatteryHelpTarget.AppInfo, BatteryHelpTarget.BatteryOptimisationList];
}
