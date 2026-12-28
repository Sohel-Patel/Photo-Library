using System.Net;
using Microsoft.EntityFrameworkCore;

namespace PhotoLibrary.Server.Tests.Auth.Recovery;

/// <summary>
/// Task 4.10, Q4: the server keeps accounts in memory (the account gate). A change written into the database by ANOTHER program
/// (the reset of the admin password on the server PC) must work within <c>Auth:AccountGateRefreshSeconds</c>.
/// </summary>
public class AccountGateRefreshTests
{
    [Fact]
    public async Task GateReadsAnAccountAgain_AfterTheRefreshTime()
    {
        await using var server = new ApiTestServer();
        await RecoveryTestKit.SetupAsync(server);
        var admin = await server.LoginAdminOkAsync();
        Assert.Equal(HttpStatusCode.OK, (await server.GetMeAsync(admin.AccessToken)).StatusCode); // the gate has read the admin now

        // What another program does: it signs the admin out in the database only.
        var now = server.Clock.GetUtcNow().UtcDateTime;
        await server.WithDatabaseAsync(async (db, _) =>
            await db.Users.ExecuteUpdateAsync(s => s.SetProperty(u => u.SignedOutAtUtc, now)));

        server.Clock.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(HttpStatusCode.OK, (await server.GetMeAsync(admin.AccessToken)).StatusCode); // still the old memory

        server.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.GetMeAsync(admin.AccessToken)).StatusCode); // read again: signed out
    }
}
