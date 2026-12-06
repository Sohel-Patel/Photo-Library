using System.Net;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.WebApp;

/// <summary>The server serves the web app at "/", and the API keeps working as before.</summary>
public sealed class WebAppHostingTests
{
    [Fact]
    public async Task HomePage_ReturnsTheWebApp()
    {
        await using var server = new ApiTestServer();

        var response = await server.GetAsync("/", accessToken: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("<div id=\"app\">", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/login")]
    [InlineData("/setup-needed")]
    public async Task AppAddress_ReturnsTheWebApp(string path)
    {
        await using var server = new ApiTestServer();

        var response = await server.GetAsync(path, accessToken: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<div id=\"app\">", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task WebApp_IsSentWithNoCache_SoUpdatesAreLoaded()
    {
        await using var server = new ApiTestServer();

        var response = await server.GetAsync("/login", accessToken: null);

        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task WebApp_LoadsTheBlazorScript_ThatTheServerHas()
    {
        await using var server = new ApiTestServer();

        var script = await server.GetAsync("/_framework/blazor.webassembly.js", accessToken: null);

        Assert.Equal(HttpStatusCode.OK, script.StatusCode);
    }

    [Fact]
    public async Task UnknownApiAddress_Gives404_NotTheWebApp()
    {
        await using var server = new ApiTestServer();

        var response = await server.GetAsync("/api/v1/no-such-endpoint", accessToken: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("<div id=\"app\">", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Api_StillNeedsALogin_AfterAddingTheWebApp()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        var response = await server.GetMeAsync(accessToken: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
