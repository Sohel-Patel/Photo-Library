using System.Net;
using PhotoLibrary.Contracts.Invites;
using static PhotoLibrary.Server.Tests.Invites.InviteTestKit;

namespace PhotoLibrary.Server.Tests.Invites;

/// <summary>The two invite endpoints need no login, so they have a limit on the number of tries (task 4.6b).</summary>
public sealed class InviteRateLimitTests
{
    private const string WrongCode = "AAAAAAAAAAAAAAAAAAAAAA";

    private static Dictionary<string, string?> Limit(int attemptsPerMinute) =>
        new() { ["Auth:InviteAttemptsPerMinute"] = attemptsPerMinute.ToString() };

    [Fact]
    public async Task TooManyInviteTries_Gives429()
    {
        await using var server = NewServer(Limit(3));
        await server.SetupAsync();

        var answers = new List<HttpResponseMessage>();
        for (var i = 0; i < 5; i++)
        {
            answers.Add(await AcceptAsync(server, WrongCode));
        }

        Assert.All(answers.Take(3), a => Assert.Equal(HttpStatusCode.Unauthorized, a.StatusCode));
        Assert.All(answers.Skip(3), a => Assert.Equal(HttpStatusCode.TooManyRequests, a.StatusCode));
    }

    [Fact]
    public async Task PeekAndAccept_ShareOneCounter()
    {
        await using var server = NewServer(Limit(2));
        await server.SetupAsync();
        await PeekAsync(server, WrongCode);
        await AcceptAsync(server, WrongCode);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await PeekAsync(server, WrongCode)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await AcceptAsync(server, WrongCode)).StatusCode);
    }

    [Fact]
    public async Task The429_SaysHowLongToWait_AndWhy()
    {
        await using var server = NewServer(Limit(1));
        await server.SetupAsync();
        await PeekAsync(server, WrongCode);

        var refused = await PeekAsync(server, WrongCode);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.InRange(int.Parse(refused.Headers.GetValues("Retry-After").Single()), 1, 60);
        Assert.Equal("Too many tries. Wait a minute and try again.", await ProblemTitleAsync(refused));
    }

    [Fact]
    public async Task WhileLimited_EvenAGoodInvite_IsRefused_AndNotUsedUp()
    {
        await using var server = NewServer(Limit(2));
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);
        await PeekAsync(server, WrongCode);
        await PeekAsync(server, WrongCode);

        var refused = await AcceptAsync(server, CodeOf(made));

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(InviteStates.Waiting, Assert.Single(await ListAsync(server, admin)).State); // it still works later
    }

    [Fact]
    public async Task TheInviteCounter_IsNotThePairingOrTheLoginCounter()
    {
        await using var server = NewServer(Limit(1));
        var admin = await server.SetupAndLoginAdminAsync();
        await PeekAsync(server, WrongCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PeekAsync(server, WrongCode)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await server.LoginAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PhotoLibrary.Server.Tests.Devices.PairingTestKit.PairAsync(server, WrongCode)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await CreateInviteAsync(server, admin)).StatusCode); // the admin's calls have no limit
    }

    [Fact]
    public async Task TheDefaultLimit_IsTenTriesAMinute()
    {
        await using var server = new PhotoLibrary.Server.Tests.Auth.ApiTestServer(); // appsettings.json only
        await server.SetupAsync();

        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++)
        {
            codes.Add((await PeekAsync(server, WrongCode)).StatusCode);
        }

        Assert.Equal(10, codes.Count(c => c == HttpStatusCode.Unauthorized));
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[10]);
    }

    [Fact]
    public async Task ATooManyTriesRefusal_IsLogged_WithoutTheCode()
    {
        await using var server = NewServer(Limit(1));
        await server.SetupAsync();
        await PeekAsync(server, WrongCode);
        await PeekAsync(server, "CODEthatMUSTnotBELOGGED"[..22]);

        var log = await server.ReadLogAsync();

        Assert.Contains("Invite refused: too many tries", log);
        Assert.DoesNotContain("CODEthatMUSTnotBELOGGED"[..22], log);
    }
}
