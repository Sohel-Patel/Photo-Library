using System.Net;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Server.Library;
using PhotoLibrary.Server.Security;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Tests.Library;
using PhotoLibrary.Server.Tests.Setup;

namespace PhotoLibrary.Server.Tests.Security;

/// <summary>Task 4.3a: the Content-Security-Policy and the other browser safety headers are on every answer.</summary>
public sealed class SecurityHeadersTests
{
    // ----- The policy text -----

    [Fact]
    public void Policy_AllowsScriptsOnlyFromTheServer_AndWebAssembly()
    {
        Assert.Contains("script-src 'self' 'wasm-unsafe-eval';", SecurityHeaders.ContentSecurityPolicy);
    }

    [Fact]
    public void Policy_NeverAllowsEvalInlineScriptsOrAnyAddress()
    {
        var policy = SecurityHeaders.ContentSecurityPolicy;

        Assert.DoesNotContain("'unsafe-eval'", policy);
        Assert.DoesNotContain("*", policy);
        Assert.DoesNotContain("http:", policy);
        Assert.DoesNotContain("https:", policy);

        // 'unsafe-inline' is allowed for styles only (Blazor writes style attributes).
        var scriptRule = Directive(policy, "script-src");
        Assert.DoesNotContain("'unsafe-inline'", scriptRule);
        Assert.Equal("'self' 'unsafe-inline'", Directive(policy, "style-src"));
    }

    [Fact]
    public void Policy_HasEveryPartTheWebAppNeeds()
    {
        var policy = SecurityHeaders.ContentSecurityPolicy;

        Assert.Equal("'self'", Directive(policy, "default-src"));
        Assert.Equal("'self' data: blob:", Directive(policy, "img-src"));   // thumbnails, the QR code, zoomed pictures
        Assert.Equal("'self' blob:", Directive(policy, "media-src"));       // video
        Assert.Equal("'self'", Directive(policy, "connect-src"));           // API, tus uploads
        Assert.Equal("'self'", Directive(policy, "font-src"));
    }

    [Fact]
    public void Policy_ClosesPluginsBaseAddressFormsAndFraming()
    {
        var policy = SecurityHeaders.ContentSecurityPolicy;

        Assert.Equal("'none'", Directive(policy, "object-src"));
        Assert.Equal("'self'", Directive(policy, "base-uri"));
        Assert.Equal("'self'", Directive(policy, "form-action"));
        Assert.Equal("'none'", Directive(policy, "frame-ancestors"));
    }

    // ----- The header on the answers (normal mode) -----

    [Theory]
    [InlineData("/")]                                     // index.html
    [InlineData("/login")]                                // the fallback page (the router shows the right screen)
    [InlineData("/_framework/blazor.webassembly.js")]     // a static file of the web app
    [InlineData("/css/app.css")]
    [InlineData("/api/v1/server/info")]                   // an API answer (200)
    [InlineData("/api/v1/auth/me")]                       // an API answer (401: no login)
    [InlineData("/api/v1/no-such-endpoint")]              // an API answer (404)
    [InlineData("/api/v1/files/0f0f0f0f0f0f4f0f8f0f0f0f0f0f0f0f/small")] // a file link with no signature (403)
    public async Task EveryAnswer_HasTheSafetyHeaders(string path)
    {
        await using var server = new ApiTestServer();

        var response = await server.GetAsync(path, accessToken: null);

        AssertSafetyHeaders(response);
    }

    [Fact]
    public async Task AnswerToAWrongMethod_HasTheSafetyHeaders()
    {
        await using var server = new ApiTestServer();

        var response = await server.Client.PostAsync("/api/v1/server/info", content: null);

        Assert.False(response.IsSuccessStatusCode); // an error answer, whichever one: it still has the headers
        AssertSafetyHeaders(response);
    }

    [Fact]
    public async Task TheHeaderValue_IsExactlyThePolicyOfTheCode()
    {
        await using var server = new ApiTestServer();

        var response = await server.GetAsync("/", accessToken: null);

        Assert.Equal(SecurityHeaders.ContentSecurityPolicy, Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
    }

    // ----- Setup wizard and "library not found" -----

    [Theory]
    [InlineData("/")]
    [InlineData("/setup")]
    [InlineData("/api/v1/server/info")]
    public async Task SetupMode_HasTheSafetyHeaders(string path)
    {
        await using var server = new SetupModeServer();

        var response = await server.Client.GetAsync(path);

        AssertSafetyHeaders(response);
    }

    [Theory]
    [InlineData("/", HttpStatusCode.OK)]
    [InlineData("/api/v1/server/info", HttpStatusCode.ServiceUnavailable)]
    [InlineData("/api/v1/assets", HttpStatusCode.ServiceUnavailable)]
    public async Task LibraryNotFoundMode_HasTheSafetyHeaders(string path, HttpStatusCode expected)
    {
        await using var test = new LibraryTestServer(libraryId: LibraryMarker.NewId()); // an id, but the folder is missing
        test.Start();

        var response = await test.Client.GetAsync(path);

        Assert.Equal(expected, response.StatusCode);
        AssertSafetyHeaders(response);
    }

    // ----- Helpers -----

    private static void AssertSafetyHeaders(HttpResponseMessage response)
    {
        Assert.Equal(SecurityHeaders.ContentSecurityPolicy, Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
    }

    /// <summary>The value of one directive, for example "'self' data:" for "img-src".</summary>
    private static string Directive(string policy, string name)
    {
        var part = policy.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Single(p => p.StartsWith(name + " ", StringComparison.Ordinal));
        return part[(name.Length + 1)..];
    }
}
