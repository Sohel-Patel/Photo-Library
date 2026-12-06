using Microsoft.AspNetCore.Http;
using PhotoLibrary.Server.Logging;
using PhotoLibrary.Server.Tests.Auth;
using Serilog.Events;

namespace PhotoLibrary.Server.Tests.Logging;

/// <summary>Which log level the one line per HTTP request gets.</summary>
public sealed class RequestLogLevelTests
{
    [Theory]
    [InlineData("/")]
    [InlineData("/login")]
    [InlineData("/_framework/dotnet.wasm")]
    [InlineData("/css/app.css")]
    public void WebAppFile_IsLoggedAtDebug(string path)
    {
        Assert.Equal(LogEventLevel.Debug, RequestLogLevel.Choose(new PathString(path), 200, failed: false));
    }

    [Theory]
    [InlineData("/api/v1/assets", 200)]
    [InlineData("/api/v1/auth/login", 401)]
    [InlineData("/api/v1/files/abc/small", 403)]
    [InlineData("/API/v1/server/info", 200)]
    public void ApiRequest_StaysAtInformation(string path, int statusCode)
    {
        Assert.Equal(LogEventLevel.Information, RequestLogLevel.Choose(new PathString(path), statusCode, failed: false));
    }

    [Fact]
    public void MissingWebAppFile_StaysAtInformation()
    {
        Assert.Equal(LogEventLevel.Information, RequestLogLevel.Choose(new PathString("/favicon.ico"), 404, failed: false));
    }

    [Theory]
    [InlineData("/api/v1/assets")]
    [InlineData("/_framework/dotnet.wasm")]
    public void ServerError_IsLoggedAsError(string path)
    {
        Assert.Equal(LogEventLevel.Error, RequestLogLevel.Choose(new PathString(path), 500, failed: false));
    }

    [Fact]
    public void RequestThatThrew_IsLoggedAsError()
    {
        Assert.Equal(LogEventLevel.Error, RequestLogLevel.Choose(new PathString("/api/v1/assets"), 200, failed: true));
    }

    [Fact]
    public void PathThatOnlyStartsLikeApi_IsAWebAppAddress()
    {
        // "/apiary" is not under "/api": only whole path parts count.
        Assert.Equal(LogEventLevel.Debug, RequestLogLevel.Choose(new PathString("/apiary"), 200, failed: false));
    }

    [Fact]
    public async Task RealServer_WritesApiRequests_ButNotWebAppFiles_AtInformationLevel()
    {
        // The test server logs at Information level (appsettings.json), so Debug lines are not written.
        await using var server = new ApiTestServer();
        await server.GetAsync("/css/app.css", accessToken: null);
        await server.GetAsync("/api/v1/server/info", accessToken: null);

        var log = await server.ReadLogAsync();

        Assert.Contains("HTTP GET /api/v1/server/info responded 200", log);
        Assert.DoesNotContain("HTTP GET /css/app.css", log);
    }
}
