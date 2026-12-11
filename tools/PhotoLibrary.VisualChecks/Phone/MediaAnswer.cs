using System.Globalization;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// One answer of the app's Debug media page (task 3.8b): a word and then <c>key=value</c> parts, for example
/// <c>found name=IMG.jpg id=external_primary/12 size=1234 pending=false</c>. A value has no space (a file name of the check has none).
/// An answer that starts with <c>FAILED</c> or <c>unknown</c> is a problem; <see cref="Problem"/> says so.
/// </summary>
public sealed class MediaAnswer
{
    private readonly Dictionary<string, string> _values;

    private MediaAnswer(string text, string word, Dictionary<string, string> values)
    {
        Text = text;
        Word = word;
        _values = values;
    }

    /// <summary>The whole answer.</summary>
    public string Text { get; }

    /// <summary>The first word (<c>found</c>, <c>notfound</c>, <c>scan</c>, <c>read</c>, <c>audit</c> ...).</summary>
    public string Word { get; }

    /// <summary>The answer is an error ("FAILED: ...", "unknown command: ...", "busy: ...", "empty command").</summary>
    public bool Problem => Word is "FAILED:" or "unknown" or "busy:" or "empty" or "working:";

    public string this[string key] => _values.TryGetValue(key, out var value) ? value : "";

    public bool Has(string key) => _values.ContainsKey(key);

    public long Number(string key) => long.TryParse(this[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : -1;

    public bool Flag(string key) => this[key] == "true";

    public static MediaAnswer Parse(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in parts.Skip(1))
        {
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0)
            {
                values[part[..equals]] = part[(equals + 1)..];
            }
        }

        return new MediaAnswer(text, parts.Length == 0 ? "" : parts[0], values);
    }

    public override string ToString() => Text;
}
