namespace PhotoLibrary.UI.Connect;

/// <summary>
/// "Never back to plain HTTP" (task 5.4c), in one place and in pure code. A phone that used an encrypted connection with a server once has a mark for
/// this server id (<see cref="IServerStore.ReadMarkAsync"/>). From then on only an https address with the key of the mark may be saved for it, and no
/// request leaves the phone in any other way. There is no "connect anyway".
/// </summary>
public static class EncryptedOnlyRule
{
    /// <summary>May this server be saved? <paramref name="markedKey"/>: the key of the mark, or null when the server never was encrypted.</summary>
    /// <param name="keyWasChecked">The new key came with a QR code from the server's own screen: the only thing that may replace the key of a mark.</param>
    public static bool MaySave(SavedServer server, string? markedKey, bool keyWasChecked)
    {
        if (server.Encrypted)
        {
            return IsComplete(server) && (markedKey is null || markedKey == server.PublicKey || keyWasChecked);
        }

        return markedKey is null;
    }

    /// <summary>May a request with this address and this key check go to the saved server NOW? The last question before it is sent.</summary>
    public static bool MaySend(SavedServer saved, Uri uri, string? pin) =>
        uri.GetLeftPart(UriPartial.Authority) == saved.Address.GetLeftPart(UriPartial.Authority)
        && pin == saved.Pin
        && (!saved.Encrypted || IsComplete(saved));

    private static bool IsComplete(SavedServer server) => server.Address.Scheme == Uri.UriSchemeHttps && server.PublicKey is not null;
}
