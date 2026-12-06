using Microsoft.JSInterop;
using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.Web.Auth;

/// <summary>How this browser is named in the person's device list, for example "Web: Chrome on Windows".</summary>
public static class BrowserDeviceName
{
    public static async Task<string> GetAsync(IJSRuntime js)
    {
        try
        {
            await using var module = await js.InvokeAsync<IJSObjectReference>("import", "./js/browser-info.js");
            return DeviceNames.FromUserAgent(await module.InvokeAsync<string>("getUserAgent"));
        }
        catch (JSException)
        {
            return DeviceNames.Unknown; // the login still works with the general name
        }
    }
}
