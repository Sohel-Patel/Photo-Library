using System.Text.RegularExpressions;
using Serilog.Core;
using Serilog.Events;

namespace PhotoLibrary.Server.Logging;

/// <summary>
/// Hides the signature of signed file links before a log line is written. With more logging turned on,
/// ASP.NET logs every request with its full URL, query included ("...&amp;sig=Xy..."). Anyone who reads the log
/// could then open those files until the links expire. So "sig=Xy..." becomes "sig-hidden" in every logged value.
/// </summary>
internal sealed partial class SignatureRedactor : ILogEventEnricher
{
    public const string Hidden = "sig-hidden";

    /// <summary>"sig=" right after "?" or "&amp;", and its value up to the next "&amp;", space or quote.</summary>
    [GeneratedRegex("""(?<=[?&])sig=[^&\s"]*""")]
    private static partial Regex Signature();

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        // ToList: we change the properties while we go through them.
        foreach (var (name, value) in logEvent.Properties.ToList())
        {
            // Values like QueryString or Uri are kept as objects: look at their text.
            if (value is ScalarValue { Value: { } raw } && raw.ToString() is { } text && text.Contains("sig=", StringComparison.Ordinal))
            {
                logEvent.AddOrUpdateProperty(new LogEventProperty(name, new ScalarValue(Signature().Replace(text, Hidden))));
            }
        }
    }
}
