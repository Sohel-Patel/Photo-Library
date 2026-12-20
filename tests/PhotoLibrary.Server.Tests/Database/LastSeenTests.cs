using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Server.Tests.Auth;
using static PhotoLibrary.Server.Tests.Devices.PairingTestKit;

namespace PhotoLibrary.Server.Tests.Database;

/// <summary>"Last seen" of a phone (Device.LastSeenUtc): written at login, refresh and pairing.</summary>
public sealed class LastSeenTests
{
    [Fact]
    public async Task Login_WritesLastSeen()
    {
        await using var server = NewServer();
        await server.SetupAsync();

        await server.LoginOkAsync("Phone A");

        var seen = await LastSeenOf(server, "Phone A");
        Assert.Equal(server.Clock.GetUtcNow().UtcDateTime, seen);
    }

    [Fact]
    public async Task Refresh_WritesLastSeen()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync("Phone A");
        server.Clock.Advance(TimeSpan.FromMinutes(12));

        var response = await server.RefreshAsync(tokens.RefreshToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(server.Clock.GetUtcNow().UtcDateTime, await LastSeenOf(server, "Phone A"));
    }

    [Fact]
    public async Task Pair_WritesLastSeen()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();
        var made = await MakeCodeAsync(server, tokens);
        server.Clock.Advance(TimeSpan.FromMinutes(1));

        await PairOkAsync(server, CodeOf(made), "Phone B");

        Assert.Equal(server.Clock.GetUtcNow().UtcDateTime, await LastSeenOf(server, "Phone B"));
    }

    [Fact]
    public async Task ARefusedRefresh_DoesNotChangeLastSeen()
    {
        await using var server = NewServer();
        await server.SetupAndLoginAsync("Phone A");
        var first = await LastSeenOf(server, "Phone A");
        server.Clock.Advance(TimeSpan.FromMinutes(5));

        var response = await server.RefreshAsync("not-a-real-refresh-token");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(first, await LastSeenOf(server, "Phone A"));
    }

    private static Task<DateTime?> LastSeenOf(ApiTestServer server, string deviceName) =>
        server.WithDatabaseAsync(async (db, _) =>
            (await db.Devices.AsNoTracking().SingleAsync(d => d.Name == deviceName)).LastSeenUtc);
}
