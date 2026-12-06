using System.Text.Json;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// The token pair as the web app keeps it in the browser's localStorage (see StoredTokens in PhotoLibrary.UI).
/// Checks read it to see what the app did by itself (refresh, logout). The values are never printed.
/// </summary>
/// <param name="RefreshAtUtc">The app gets a new pair from this moment: when 20 % of the access token's life is left.</param>
/// <param name="ExpiresAtUtc">The moment the access token stops working.</param>
public sealed record SavedTokens(string AccessToken, string RefreshToken, DateTimeOffset RefreshAtUtc, DateTimeOffset ExpiresAtUtc)
{
    /// <summary>How long the access token lives in total: the last 20 % is the time between the two moments.</summary>
    public TimeSpan Lifetime => (ExpiresAtUtc - RefreshAtUtc) * 5;

    /// <summary>Reads the localStorage value. False when it is missing, broken, or not a token pair.</summary>
    public static bool TryParse(string? json, out SavedTokens? tokens)
    {
        tokens = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<SavedTokens>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (parsed is null
                || string.IsNullOrEmpty(parsed.AccessToken)
                || string.IsNullOrEmpty(parsed.RefreshToken)
                || parsed.ExpiresAtUtc <= parsed.RefreshAtUtc)
            {
                return false;
            }

            tokens = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Never show the tokens, for example in a log line.</summary>
    public override string ToString() => "SavedTokens (hidden)";
}
