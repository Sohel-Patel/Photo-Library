using System.Net;
using PhotoLibrary.Contracts.Devices;
using static PhotoLibrary.Server.Tests.Devices.PairingTestKit;

namespace PhotoLibrary.Server.Tests.Devices;

/// <summary>POST /devices/pair needs no login, so it has a limit on the number of tries (task 3.5a).</summary>
public sealed class PairRateLimitTests
{
    private static Dictionary<string, string?> Limit(int attemptsPerMinute) =>
        new() { ["Auth:PairAttemptsPerMinute"] = attemptsPerMinute.ToString() };

    [Fact]
    public async Task TooManyTries_InAShortTime_Get429()
    {
        await using var server = NewServer(Limit(3));
        await server.SetupAsync();

        var answers = new List<HttpResponseMessage>();
        for (var i = 0; i < 5; i++)
        {
            answers.Add(await PairAsync(server, "AAAAAAAAAAAAAAAAAAAAAA")); // wrong tries
        }

        Assert.All(answers.Take(3), a => Assert.Equal(HttpStatusCode.Unauthorized, a.StatusCode)); // answered as usual
        Assert.All(answers.Skip(3), a => Assert.Equal(HttpStatusCode.TooManyRequests, a.StatusCode));
    }

    [Fact]
    public async Task The429_SaysHowLongToWait_AndWhy()
    {
        await using var server = NewServer(Limit(1));
        await server.SetupAsync();
        await PairAsync(server, "AAAAAAAAAAAAAAAAAAAAAA");

        var refused = await PairAsync(server, "AAAAAAAAAAAAAAAAAAAAAA");

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        var seconds = int.Parse(refused.Headers.GetValues("Retry-After").Single());
        Assert.InRange(seconds, 1, 60);
        Assert.Equal("Too many tries. Wait a minute and try again.", await ProblemTitleAsync(refused));
    }

    [Fact]
    public async Task WhileLimited_EvenAGoodCode_IsRefused_AndNotUsedUp()
    {
        await using var server = NewServer(Limit(2));
        var tokens = await server.SetupAndLoginAsync();
        var made = await MakeCodeAsync(server, tokens);
        await PairAsync(server, "AAAAAAAAAAAAAAAAAAAAAA");
        await PairAsync(server, "BBBBBBBBBBBBBBBBBBBBBB");

        var refused = await PairAsync(server, CodeOf(made));

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(PairingCodeStates.Waiting, (await StatusAsync(server, tokens, made.Id)).State); // the code still works later
    }

    [Fact]
    public async Task TheLimit_IsOnlyOnPairing_LoginAndMakingACodeStillWork()
    {
        await using var server = NewServer(Limit(1));
        var tokens = await server.SetupAndLoginAsync();
        await PairAsync(server, "AAAAAAAAAAAAAAAAAAAAAA");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PairAsync(server, "AAAAAAAAAAAAAAAAAAAAAA")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await server.LoginAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await CreateCodeAsync(server, tokens)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await server.GetMeAsync(tokens.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task TheLimit_ComesFromTheSetting()
    {
        await using var server = NewServer(Limit(6));
        await server.SetupAsync();

        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 8; i++)
        {
            codes.Add((await PairAsync(server, "AAAAAAAAAAAAAAAAAAAAAA")).StatusCode);
        }

        Assert.Equal(6, codes.Count(c => c == HttpStatusCode.Unauthorized));
        Assert.Equal(2, codes.Count(c => c == HttpStatusCode.TooManyRequests));
    }

    [Fact]
    public async Task TheDefaultLimit_IsTenTriesAMinute()
    {
        // A server with no special setting uses appsettings.json.
        await using var server = new PhotoLibrary.Server.Tests.Auth.ApiTestServer();
        await server.SetupAsync();

        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++)
        {
            codes.Add((await PairAsync(server, "AAAAAAAAAAAAAAAAAAAAAA")).StatusCode);
        }

        Assert.Equal(10, codes.Count(c => c == HttpStatusCode.Unauthorized));
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[10]);
    }

    [Fact]
    public async Task ATooManyTriesRefusal_IsLogged_WithoutTheCode()
    {
        await using var server = NewServer(Limit(1));
        await server.SetupAsync();
        await PairAsync(server, "AAAAAAAAAAAAAAAAAAAAAA");
        await PairAsync(server, "CODEthatMUSTnotBELOGGED"[..22]);

        var log = await server.ReadLogAsync();

        Assert.Contains("too many tries", log);
        Assert.DoesNotContain("CODEthatMUSTnotBELOGGED"[..22], log);
    }
}
