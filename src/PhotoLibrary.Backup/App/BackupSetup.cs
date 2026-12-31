namespace PhotoLibrary.Backup.App;

/// <summary>What a button of the "Set up backup" screen does.</summary>
public enum SetupAction
{
    None,

    /// <summary>Android's question for photos and videos (on Android 14+ it also offers "Select photos").</summary>
    AskPhotos,

    /// <summary>Android's question for the location inside photos.</summary>
    AskLocation,

    /// <summary>Android's question for notifications.</summary>
    AskNotifications,

    /// <summary>Android no longer shows its question: open the app's page in the Settings app.</summary>
    OpenSettings,
}

/// <summary>One line of the "Set up backup" screen.</summary>
/// <param name="Key"><c>photos</c>, <c>location</c> or <c>notifications</c> (the page's test ids).</param>
/// <param name="Title">What it is about: "Photos and videos".</param>
/// <param name="State">The state in a few words: "Allowed", "Only some photos allowed", "Not allowed".</param>
/// <param name="Ok">Allowed as backup needs it.</param>
/// <param name="Required">Backup cannot start without it (notifications are only nice to have).</param>
/// <param name="Explain">Why it matters; null when it is fine.</param>
/// <param name="Action">What the button does (<see cref="SetupAction.None"/>: no button).</param>
/// <param name="ButtonText">The button's words.</param>
public sealed record SetupRow(string Key, string Title, string State, bool Ok, bool Required, string? Explain, SetupAction Action, string? ButtonText);

/// <summary>
/// What the "Set up backup" screen shows (task 3.8b), worked out from the permissions. Plain C#, so every rule and every word is tested on
/// the PC; the Razor page only draws these fields.
/// </summary>
/// <param name="Headline">The big line.</param>
/// <param name="Rows">Photos and videos, location in photos, notifications.</param>
/// <param name="Ready">Everything backup needs is allowed (notifications are not needed).</param>
public sealed record BackupSetup(string Headline, IReadOnlyList<SetupRow> Rows, bool Ready)
{
    public const string TitleText = "Set up backup";

    public const string Intro =
        "Backup copies your photos and videos to your server, exactly as they are on the phone. " +
        "For that, Android needs your permission.";

    public const string ReadyHeadline = "Backup is ready: the app can read all your photos and videos with their place.";

    public const string NotReadyHeadline = "Backup needs a permission before it can start.";

    /// <summary>The setup page's words about the automatic backup (task 5.3e), above the switch.</summary>
    public const string AutomaticText =
        "Backup is automatic. After your first \"Backup now\", your phone backs up new photos by itself, about once a day. " +
        "Not at once: Android decides when.";

    /// <summary>The words above the setup page's switch: they follow it, so an updated phone (off) is not told that backup is automatic.</summary>
    public static string AutomaticTextFor(bool on) => on ? AutomaticText : BackupTexts.AutoOffText;

    public const string PhotosTitle = "Photos and videos";
    public const string LocationTitle = "Location in photos";
    public const string NotificationsTitle = "Notifications";

    public const string Allowed = "Allowed";
    public const string NotAllowed = "Not allowed";
    public const string OnlySomeAllowed = "Only some photos allowed";
    public const string NotificationsOffState = "Off";

    public const string AllowPhotosButton = "Allow photos and videos";
    public const string AllowAllButton = "Allow all";
    public const string AllowLocationButton = "Allow photo location";
    public const string AllowNotificationsButton = "Allow notifications";
    public const string OpenSettingsButton = "Open settings";

    public const string AllowPhotosFirst = "Allow all photos and videos first. Android asks about the place after that.";

    public const string AndroidNoLongerAsks = "Android will not ask again. Open the app's page in Settings and allow it there.";

    /// <summary>The "Set up backup" screen for the permissions as they are now.</summary>
    public static BackupSetup From(PermissionSnapshot permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);

        var rows = new List<SetupRow>
        {
            PhotosRow(permissions),
            LocationRow(permissions),
            NotificationsRow(permissions),
        };

        var ready = permissions.AllowsBackup;
        return new BackupSetup(ready ? ReadyHeadline : NotReadyHeadline, rows, ready);
    }

    /// <summary>
    /// Whether "Set up backup" shows the card "What to back up" (task 5.2d). Only until the first backup has run, and only when everything a
    /// backup needs is allowed (notifications are not needed). While a permission is missing the permission rows follow the intro, so their
    /// buttons are on the first screen.
    /// </summary>
    public static bool OffersChoice(PermissionSnapshot permissions, bool hasRunBefore)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        return !hasRunBefore && permissions.AllowsBackup;
    }

    private static SetupRow PhotosRow(PermissionSnapshot permissions)
    {
        var (state, explain, button) = permissions.Photos switch
        {
            PhotoAccess.All => (Allowed, null, null),
            PhotoAccess.SelectedOnly => (OnlySomeAllowed, BackupTexts.OnlySomePhotos, AllowAllButton),
            _ => (NotAllowed, BackupTexts.PhotosNotAllowed, AllowPhotosButton),
        };

        return Build("photos", PhotosTitle, state, permissions.Photos == PhotoAccess.All, true, explain, SetupAction.AskPhotos, button, permissions.CanAskPhotos);
    }

    private static SetupRow LocationRow(PermissionSnapshot permissions)
    {
        if (permissions.PhotoLocation)
        {
            return Build("location", LocationTitle, Allowed, true, true, null, SetupAction.AskLocation, null, true);
        }

        // Android 14+ shows no question for the place until ALL photos are allowed (not before, not for "only some"): no button then (it would do nothing).
        if (permissions.LocationNeedsPhotosFirst && permissions.Photos != PhotoAccess.All)
        {
            return new SetupRow("location", LocationTitle, NotAllowed, false, true, AllowPhotosFirst, SetupAction.None, null);
        }

        return Build("location", LocationTitle, NotAllowed, false, true, BackupTexts.LocationNotAllowed, SetupAction.AskLocation, AllowLocationButton, permissions.CanAskLocation);
    }

    private static SetupRow NotificationsRow(PermissionSnapshot permissions) =>
        permissions.Notifications
            ? Build("notifications", NotificationsTitle, Allowed, true, false, null, SetupAction.AskNotifications, null, true)
            : Build("notifications", NotificationsTitle, NotificationsOffState, false, false, BackupTexts.NotificationsOff, SetupAction.AskNotifications, AllowNotificationsButton, permissions.CanAskNotifications);

    // A row that is fine has no button. A row that is not fine has the button of its permission while Android still asks, and
    // "Open settings" (with the reason) once it does not.
    private static SetupRow Build(string key, string title, string state, bool ok, bool required, string? explain, SetupAction ask, string? askButton, bool canAsk)
    {
        if (ok)
        {
            return new SetupRow(key, title, state, true, required, null, SetupAction.None, null);
        }

        return canAsk
            ? new SetupRow(key, title, state, false, required, explain, ask, askButton)
            : new SetupRow(key, title, state, false, required, $"{explain} {AndroidNoLongerAsks}", SetupAction.OpenSettings, OpenSettingsButton);
    }
}
