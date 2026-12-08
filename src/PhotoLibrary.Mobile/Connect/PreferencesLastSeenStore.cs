using System.Globalization;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile.Connect;

/// <summary>
/// Keeps "when did I last see the server on" in the app's <c>Preferences</c> (a private file of the app), so the chip can still say
/// "Server is off · last seen yesterday 18:42" after the app was restarted away from home. Only a time is kept: nothing secret.
/// The status watch deletes it when the person logs out or chooses another server.
/// </summary>
public sealed class PreferencesLastSeenStore : ILastSeenStore
{
    private const string Key = "server.lastSeen";

    public DateTimeOffset? Read()
    {
        var text = Preferences.Default.Get(Key, "");

        // Anything damaged counts as "never seen".
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds))
        {
            return null;
        }

        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    public void Save(DateTimeOffset lastSeen) =>
        Preferences.Default.Set(Key, lastSeen.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));

    public void Delete() => Preferences.Default.Remove(Key);
}
