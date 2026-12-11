using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>The buttons of Android's permission question that a check may press.</summary>
public enum PermissionButton
{
    /// <summary>"Allow" (or "While using the app": the one that gives the permission).</summary>
    Allow,

    /// <summary>"Allow all" (Android 14+, photos and videos).</summary>
    AllowAll,

    /// <summary>"Select photos and videos" (Android 14+): only the photos the person picks.</summary>
    SelectPhotos,

    /// <summary>"Don't allow".</summary>
    Deny,
}

/// <summary>One screen element of a <c>uiautomator dump</c>.</summary>
public sealed record UiNode(string Package, string ResourceId, string Text, bool Clickable, int Left, int Top, int Right, int Bottom, string Description = "")
{
    public (int X, int Y) Middle => ((Left + Right) / 2, (Top + Bottom) / 2);
}

/// <summary>
/// Android's own permission question ("Allow &lt;app&gt; to access photos and videos on this device?"), read from a <c>uiautomator dump</c> (task 3.8b).
/// Phones differ: the stock Android window has fixed button ids (<c>permission_allow_button</c> ...), ColorOS wraps it in its own package, so the
/// ids are looked for by their END and, when a phone has none, the visible words are used. Pure reading here, tested without a phone.
/// </summary>
public static partial class PermissionDialog
{
    // The id endings of the stock window. The same ids are used by Google's permission controller and (mostly) by the phone makers' copies.
    private static readonly (PermissionButton Button, string[] IdEndings, string[] Words)[] Table =
    [
        (PermissionButton.AllowAll, ["permission_allow_all_button", "permission_allow_always_button"], ["Allow all"]),
        (PermissionButton.SelectPhotos, ["permission_allow_selected_button"], ["Select photos and videos", "Select photos", "Select more"]),
        (PermissionButton.Allow, ["permission_allow_button", "permission_allow_foreground_only_button", "permission_allow_one_time_button"], ["Allow", "While using the app", "Allow while using app", "Allow only while using the app"]),
        (PermissionButton.Deny, ["permission_deny_button", "permission_deny_and_dont_ask_again_button"], ["Don't allow", "Deny", "Don’t allow", "Don't allow and don't ask again", "Deny & don't ask again"]),
    ];

    /// <summary>Every element of the dump that has a place on the screen.</summary>
    public static IReadOnlyList<UiNode> Nodes(string uiautomatorXml)
    {
        var nodes = new List<UiNode>();
        foreach (Match match in NodePattern().Matches(uiautomatorXml))
        {
            var attributes = AttributePattern().Matches(match.Value).ToDictionary(m => m.Groups["name"].Value, m => System.Net.WebUtility.HtmlDecode(m.Groups["value"].Value));
            if (!attributes.TryGetValue("bounds", out var bounds) || BoundsPattern().Match(bounds) is not { Success: true } place)
            {
                continue;
            }

            int N(string name) => int.Parse(place.Groups[name].Value, CultureInfo.InvariantCulture);
            nodes.Add(new UiNode(
                attributes.GetValueOrDefault("package", ""),
                attributes.GetValueOrDefault("resource-id", ""),
                attributes.GetValueOrDefault("text", ""),
                attributes.GetValueOrDefault("clickable", "false") == "true",
                N("l"), N("t"), N("r"), N("b"),
                attributes.GetValueOrDefault("content-desc", "")));
        }

        return nodes;
    }

    /// <summary>The place of a button (its middle), or null when this dump does not show it. A button found by its id wins over one found by its words.</summary>
    public static UiNode? Find(string uiautomatorXml, PermissionButton button)
    {
        var (_, idEndings, words) = Table.Single(row => row.Button == button);
        var nodes = Nodes(uiautomatorXml);

        var byId = nodes.FirstOrDefault(n => idEndings.Any(ending => n.ResourceId.EndsWith(ending, StringComparison.Ordinal)));
        if (byId is not null)
        {
            return byId;
        }

        // No known id: a clickable element whose whole text is one of the words (a longer sentence such as the question itself never matches).
        return nodes.FirstOrDefault(n => n.Clickable && words.Any(word => string.Equals(n.Text.Trim(), word, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Is a permission question on the screen? (any of the answer buttons is there)</summary>
    public static bool IsShown(string uiautomatorXml) =>
        Find(uiautomatorXml, PermissionButton.Deny) is not null || Find(uiautomatorXml, PermissionButton.Allow) is not null || Find(uiautomatorXml, PermissionButton.AllowAll) is not null;

    /// <summary>The package that shows the question (for the notes of a report), or "" when there is none.</summary>
    public static string PackageOf(string uiautomatorXml) =>
        (Find(uiautomatorXml, PermissionButton.Deny) ?? Find(uiautomatorXml, PermissionButton.Allow) ?? Find(uiautomatorXml, PermissionButton.AllowAll))?.Package ?? "";

    /// <summary>The words of every clickable element, for a note when a phone shows a window the check does not know.</summary>
    public static string Describe(string uiautomatorXml) =>
        string.Join(" | ", Nodes(uiautomatorXml).Where(n => n.Clickable && (n.Text.Length > 0 || n.ResourceId.Length > 0)).Select(n => $"{n.ResourceId.Split('/').Last()}=\"{n.Text}\"").Take(14));

    [GeneratedRegex(@"<node [^>]*?/?>")]
    private static partial Regex NodePattern();

    [GeneratedRegex(@"(?<name>[\w-]+)=""(?<value>[^""]*)""")]
    private static partial Regex AttributePattern();

    [GeneratedRegex(@"\[(?<l>\d+),(?<t>\d+)\]\[(?<r>\d+),(?<b>\d+)\]")]
    private static partial Regex BoundsPattern();
}
