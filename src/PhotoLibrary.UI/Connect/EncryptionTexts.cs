namespace PhotoLibrary.UI.Connect;

/// <summary>The lines about the connection on the Settings tab (task 5.4d).</summary>
public static class EncryptionTexts
{
    public const string Encrypted = "Connection: encrypted";

    public const string NotYet = "Connection: not encrypted yet";

    /// <summary>The key was seen for the first time without a QR code that names it (question H8).</summary>
    public const string NotChecked =
        "The app saved this server's security key at the first connection. A QR code from the server's web page also checks the key.";

    public static string For(SavedServer server) => server.Address.Scheme == Uri.UriSchemeHttps ? Encrypted : NotYet;

    public static string? NoteFor(SavedServer server) => server is { Encrypted: true, KeyFromFirstContact: true } ? NotChecked : null;
}
