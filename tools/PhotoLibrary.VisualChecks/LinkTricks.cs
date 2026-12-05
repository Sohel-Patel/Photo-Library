namespace PhotoLibrary.VisualChecks;

/// <summary>Small changes to signed links, to check that the server refuses changed links.</summary>
public static class LinkTricks
{
    /// <summary>The same link with exactly one letter of the <c>sig</c> value changed.</summary>
    public static string ChangeOneSignatureLetter(string url)
    {
        var start = FindSignature(url);
        var letter = url[start];
        var other = letter == 'A' ? 'B' : 'A';
        return string.Concat(url.AsSpan(0, start), other.ToString(), url.AsSpan(start + 1));
    }

    /// <summary>The same link for another file kind, for example "small" to "original". The signature stays the same.</summary>
    public static string ChangeKind(string url, string fromKind, string toKind)
    {
        var from = $"/{fromKind}?";
        if (!url.Contains(from, StringComparison.Ordinal))
        {
            throw new ArgumentException($"The link has no '{from}' part.", nameof(url));
        }

        return url.Replace(from, $"/{toKind}?", StringComparison.Ordinal);
    }

    private static int FindSignature(string url)
    {
        var index = url.IndexOf("sig=", StringComparison.Ordinal);
        if (index < 0 || index + 4 >= url.Length)
        {
            throw new ArgumentException("The link has no sig value.", nameof(url));
        }

        return index + 4;
    }
}
