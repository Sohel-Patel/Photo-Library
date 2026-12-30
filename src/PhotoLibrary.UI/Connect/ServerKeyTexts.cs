namespace PhotoLibrary.UI.Connect;

/// <summary>The words for "the server's key changed" (task 4.9d). No address is in them: the found one could be a stranger's.</summary>
public static class ServerKeyTexts
{
    public const string Headline = "Your server's security key has changed.";

    public const string Explanation =
        "The app did not connect to it by itself. If the server was reinstalled or moved, scan a new QR code from the server's web page. " +
        "If you are not sure, ask the person who runs the server first.";

    public const string TypeTheAddress = "Type the address";

    public const string NotNow = "Not now";

    /// <summary>Both parts, for the Connect screen (the address box is already there).</summary>
    public const string Whole = Headline + " " + Explanation;
}
