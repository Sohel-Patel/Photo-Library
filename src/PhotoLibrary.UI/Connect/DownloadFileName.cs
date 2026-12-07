using System.Globalization;
using System.Text;

namespace PhotoLibrary.UI.Connect;

/// <summary>
/// Makes the name of a downloaded file safe (task 3.3c). The name comes from the server (it is the name the file had on the phone),
/// and Android's DownloadManager puts it into the shared Downloads folder, so it must be a plain file name:
/// <list type="bullet">
/// <item>no folder part: only what comes after the last <c>/</c> or <c>\</c> is kept (so <c>../../x.jpg</c> becomes <c>x.jpg</c>);</item>
/// <item>no control characters and no invisible "format" characters (a right-to-left mark can make <c>gpj.exe</c> look like <c>exe.jpg</c>);</item>
/// <item>the characters Android file systems refuse (<c>: * ? " &lt; &gt; |</c>) become <c>_</c>;</item>
/// <item>no spaces or dots at the ends (no hidden file, no <c>..</c>);</item>
/// <item>not longer than <see cref="MaxLength"/> characters; the extension is kept;</item>
/// <item>nothing left: <c>photo</c>.</item>
/// </list>
/// </summary>
public static class DownloadFileName
{
    public const int MaxLength = 120;
    public const string Fallback = "photo";

    public static string Clean(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return Fallback;
        }

        var lastPart = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];

        var text = new StringBuilder(lastPart.Length);
        foreach (var letter in lastPart)
        {
            var kind = char.GetUnicodeCategory(letter);
            if (char.IsControl(letter) || kind is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                continue;
            }

            text.Append(letter is ':' or '*' or '?' or '"' or '<' or '>' or '|' ? '_' : letter);
        }

        var cleaned = TrimDotsAndSpaces(text.ToString());
        if (cleaned.Length > MaxLength)
        {
            cleaned = Shorten(cleaned);
        }

        return cleaned.Length == 0 ? Fallback : cleaned;
    }

    private static string TrimDotsAndSpaces(string name)
    {
        var start = 0;
        var end = name.Length;
        while (start < end && (name[start] == '.' || char.IsWhiteSpace(name[start])))
        {
            start++;
        }

        while (end > start && (name[end - 1] == '.' || char.IsWhiteSpace(name[end - 1])))
        {
            end--;
        }

        return name[start..end];
    }

    // Cuts the middle of the name, not the extension (".jpg" must stay).
    private static string Shorten(string name)
    {
        var dot = name.LastIndexOf('.');
        var extension = dot > 0 && name.Length - dot <= 12 ? name[dot..] : "";
        var keep = MaxLength - extension.Length;
        if (char.IsHighSurrogate(name[keep - 1]))
        {
            keep--; // do not cut an emoji in half
        }

        return name[..keep].TrimEnd('.', ' ') + extension;
    }
}
