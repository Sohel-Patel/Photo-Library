using System.Text.Json;
using Microsoft.JSInterop;
using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.Web.Auth;

/// <summary>
/// Keeps the token pair in the browser's localStorage, under one key.
/// <para>
/// Why localStorage: it survives a page reload and a browser restart, and all tabs share it, so the person
/// logs in once. sessionStorage would ask again in every new tab, and memory only would ask again after
/// every reload. The risk: a foreign script running inside our page could read it. Our pages show no HTML
/// from users and Blazor escapes all text, so that risk is small.
/// </para>
/// </summary>
public sealed class LocalStorageTokenStore(IJSRuntime js) : ITokenStore
{
    public const string Key = "photolibrary.tokens";

    public async Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken)
    {
        var json = await js.InvokeAsync<string?>("localStorage.getItem", cancellationToken, Key);
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<StoredTokens>(json);
        }
        catch (JsonException)
        {
            return null; // damaged or from an old version: log in again
        }
    }

    public async Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken) =>
        await js.InvokeVoidAsync("localStorage.setItem", cancellationToken, Key, JsonSerializer.Serialize(tokens));

    public async Task DeleteAsync(CancellationToken cancellationToken) =>
        await js.InvokeVoidAsync("localStorage.removeItem", cancellationToken, Key);
}
