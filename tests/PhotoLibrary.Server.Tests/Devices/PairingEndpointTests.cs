using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Devices;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Networking;
using PhotoLibrary.Server.Tests.Auth;
using static PhotoLibrary.Server.Tests.Devices.PairingTestKit;

namespace PhotoLibrary.Server.Tests.Devices;

/// <summary>Pairing a phone with a QR code: the endpoints under /api/v1/devices (task 3.5a).</summary>
public sealed class PairingEndpointTests
{
    // ----- Making a code -----

    [Fact]
    public async Task MakingACode_NeedsALogin()
    {
        await using var server = NewServer();
        await server.SetupAsync();

        var response = await SendAsync(server, HttpMethod.Post, "/api/v1/devices/pairing-codes");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ANewCode_GivesALinkWithTheServerId_AndIsWaiting()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();
        var serverId = (await server.Client.GetFromJsonAsync<PhotoLibrary.Contracts.Server.ServerInfoResponse>("/api/v1/server/info"))!.ServerId!.Value;

        var made = await MakeCodeAsync(server, tokens);

        Assert.StartsWith($"http://192.168.1.20:5080/pair#v=1&id={serverId:N}&code=", made.PairingLink);
        Assert.Equal(22, CodeOf(made).Length);
        Assert.Equal(["http://192.168.1.20:5080"], made.Addresses);
        Assert.Equal(PairingCodeStates.Waiting, (await StatusAsync(server, tokens, made.Id)).State);
    }

    [Fact]
    public async Task TheCodeIsValidForTheSettingMinutes()
    {
        await using var server = NewServer(new Dictionary<string, string?> { ["Auth:PairingCodeMinutes"] = "3" });
        var tokens = await server.SetupAndLoginAsync();

        var made = await MakeCodeAsync(server, tokens);

        Assert.Equal(server.Clock.GetUtcNow().AddMinutes(3), made.ExpiresAtUtc, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task TheQrText_HasNoPassword_NoUserName_NoToken()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();

        var made = await MakeCodeAsync(server, tokens);

        Assert.DoesNotContain(ApiTestServer.MemberPassword, made.PairingLink);
        Assert.DoesNotContain(ApiTestServer.MemberName, made.PairingLink);
        Assert.DoesNotContain(tokens.AccessToken, made.PairingLink);
        Assert.DoesNotContain(tokens.RefreshToken, made.PairingLink);
        Assert.DoesNotContain("@", made.PairingLink); // no "user:password@" part
    }

    [Fact]
    public async Task ThePageAddress_GoesFirst_WhenAPhoneCanUseIt()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();

        var made = await MakeCodeAsync(server, tokens, host: "192.168.56.1:5080");

        Assert.Equal(["http://192.168.56.1:5080", "http://192.168.1.20:5080"], made.Addresses);
        Assert.StartsWith("http://192.168.56.1:5080/pair#", made.PairingLink);
        Assert.Contains("&also=http%3A%2F%2F192.168.1.20%3A5080", made.PairingLink);
    }

    [Theory]
    [InlineData("localhost:5080")]
    [InlineData("127.0.0.1:5080")]
    [InlineData("[::1]:5080")]
    [InlineData("8.8.8.8:5080")]
    public async Task ThePageAddress_IsLeftOut_WhenOnlyThisComputerOrTheInternetCouldUseIt(string host)
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();

        var made = await MakeCodeAsync(server, tokens, host: host);

        Assert.Equal(["http://192.168.1.20:5080"], made.Addresses);
        Assert.DoesNotContain(host, made.PairingLink);
    }

    [Fact]
    public async Task ThePairingAddressesSetting_IsUsedInTheLink()
    {
        await using var server = NewServer(new Dictionary<string, string?> { ["PairingAddresses:0"] = "http://127.0.0.1:41000" });
        var tokens = await server.SetupAndLoginAsync();

        var made = await MakeCodeAsync(server, tokens);

        Assert.Equal(["http://127.0.0.1:41000"], made.Addresses); // replaces the found address
        Assert.StartsWith("http://127.0.0.1:41000/pair#", made.PairingLink);
    }

    [Fact]
    public async Task ListenOnNetworkOff_Gives409_WithTheReason()
    {
        await using var server = NewServer(new Dictionary<string, string?> { ["ListenOnNetwork"] = "false" });
        var tokens = await server.SetupAndLoginAsync();

        var response = await CreateCodeAsync(server, tokens);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("ListenOnNetwork", await ProblemTitleAsync(response));
    }

    [Fact]
    public async Task NoNetworkAtAll_Gives409()
    {
        await using var server = NewServer(adapters: new NetworkAdapterInfo("Wi-Fi", false, false, true, []));
        var tokens = await server.SetupAndLoginAsync();

        var response = await CreateCodeAsync(server, tokens);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    // ----- Pairing -----

    [Fact]
    public async Task APhone_WithTheCode_IsLoggedIn_WithoutAPassword()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();
        var made = await MakeCodeAsync(server, tokens);

        var paired = await PairOkAsync(server, CodeOf(made), "  Galaxy S21 FE  ");

        Assert.Equal(ApiTestServer.MemberName, paired.UserName);
        var me = await server.GetAsync("/api/v1/auth/me", paired.Tokens.AccessToken);
        var current = (await me.Content.ReadFromJsonAsync<CurrentUserResponse>())!;
        Assert.Equal(ApiTestServer.MemberName, current.UserName);
        Assert.Equal(Roles.User, current.Role);

        // The phone is a new, normal device with its trimmed name.
        var devices = await server.WithDatabaseAsync((db, _) => db.Devices.AsNoTracking().ToListAsync());
        var phone = Assert.Single(devices, d => d.Id == current.DeviceId);
        Assert.Equal("Galaxy S21 FE", phone.Name);
    }

    [Fact]
    public async Task ThePairedPhone_CanRefresh_AndLogOut_LikeAnyDevice()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();
        var paired = await PairOkAsync(server, CodeOf(await MakeCodeAsync(server, tokens)));

        var refreshed = await server.RefreshAsync(paired.Tokens.RefreshToken);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var newTokens = (await refreshed.Content.ReadFromJsonAsync<TokenResponse>())!;

        var logout = await SendAsync(server, HttpMethod.Post, "/api/v1/auth/logout", newTokens.AccessToken);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.RefreshAsync(newTokens.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task EachPerson_PairsTheirOwnPhone()
    {
        await using var server = NewServer();
        await server.SetupAndLoginAsync();
        await server.CreateUserAsync("other", "another long password");
        var other = (await (await server.LoginAsync("other", "another long password")).Content.ReadFromJsonAsync<TokenResponse>())!;

        var paired = await PairOkAsync(server, CodeOf(await MakeCodeAsync(server, other)));

        Assert.Equal("other", paired.UserName);
        var me = (await (await server.GetAsync("/api/v1/auth/me", paired.Tokens.AccessToken)).Content.ReadFromJsonAsync<CurrentUserResponse>())!;
        Assert.Equal("other", me.UserName);
        Assert.Equal(Roles.User, me.Role); // not the admin
    }

    [Fact]
    public async Task TheSameCodeTwice_IsRefused_AsAlreadyUsed()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();
        var code = CodeOf(await MakeCodeAsync(server, tokens));
        await PairOkAsync(server, code);

        var second = await PairAsync(server, code);

        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
        Assert.Equal("This code was already used.", await ProblemTitleAsync(second));
    }

    [Fact]
    public async Task AnExpiredCode_IsRefused()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();
        var made = await MakeCodeAsync(server, tokens);

        server.Clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));

        var response = await PairAsync(server, CodeOf(made));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("This code has expired.", await ProblemTitleAsync(response));
        Assert.Equal(PairingCodeStates.Expired, (await StatusAsync(server, tokens, made.Id)).State);
    }

    [Fact]
    public async Task ACodeJustBeforeTheEnd_StillWorks()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();
        var made = await MakeCodeAsync(server, tokens);

        server.Clock.Advance(TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(59));

        await PairOkAsync(server, CodeOf(made));
    }

    [Fact]
    public async Task ACancelledCode_IsRefused()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();
        var made = await MakeCodeAsync(server, tokens);

        var cancel = await SendAsync(server, HttpMethod.Delete, $"/api/v1/devices/pairing-codes/{made.Id}", tokens.AccessToken);

        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        var response = await PairAsync(server, CodeOf(made));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("This code is not valid.", await ProblemTitleAsync(response));
        Assert.Equal(PairingCodeStates.Cancelled, (await StatusAsync(server, tokens, made.Id)).State);
    }

    [Fact]
    public async Task Cancelling_ACodeThatWasUsedAlready_ChangesNothing()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();
        var made = await MakeCodeAsync(server, tokens);
        await PairOkAsync(server, CodeOf(made));

        // The page cancels its code when it is left, also when the phone came first. That is fine and keeps the state.
        var cancel = await SendAsync(server, HttpMethod.Delete, $"/api/v1/devices/pairing-codes/{made.Id}", tokens.AccessToken);

        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        Assert.Equal(PairingCodeStates.Used, (await StatusAsync(server, tokens, made.Id)).State);
    }

    [Fact]
    public async Task ANewCode_CancelsTheOlderUnusedOne()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();
        var first = await MakeCodeAsync(server, tokens);

        var second = await MakeCodeAsync(server, tokens);

        Assert.Equal(PairingCodeStates.Cancelled, (await StatusAsync(server, tokens, first.Id)).State);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PairAsync(server, CodeOf(first))).StatusCode);
        await PairOkAsync(server, CodeOf(second));
    }

    [Fact]
    public async Task ANewCode_DoesNotTouchAnotherPersonsCode()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAsync();
        await server.CreateUserAsync("other", "another long password");
        var other = (await (await server.LoginAsync("other", "another long password")).Content.ReadFromJsonAsync<TokenResponse>())!;
        var othersCode = await MakeCodeAsync(server, other);

        await MakeCodeAsync(server, admin);

        Assert.Equal(PairingCodeStates.Waiting, (await StatusAsync(server, other, othersCode.Id)).State);
    }

    [Fact]
    public async Task TwoPhonesAtTheSameMoment_OnlyOneWins()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();

        for (var round = 0; round < 5; round++)
        {
            var code = CodeOf(await MakeCodeAsync(server, tokens));

            var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(n => PairAsync(server, code, $"Phone {n}")));

            Assert.Equal(1, answers.Count(a => a.StatusCode == HttpStatusCode.OK));
            Assert.Equal(3, answers.Count(a => a.StatusCode == HttpStatusCode.Unauthorized));
        }

        // Only the winners made devices: the login's device + one per round (the losers made none).
        var devices = await server.WithDatabaseAsync((db, _) => db.Devices.CountAsync());
        Assert.Equal(1 + 5, devices);
    }

    [Fact]
    public async Task OnlyTheHashOfTheCode_IsStored()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();
        var code = CodeOf(await MakeCodeAsync(server, tokens));

        var rows = await server.WithDatabaseAsync((db, _) => db.PairingCodes.AsNoTracking().ToListAsync());

        var row = Assert.Single(rows);
        Assert.Equal(PairingCodeGenerator.Hash(code), row.CodeHash);
        Assert.NotEqual(code, row.CodeHash);
    }

    [Fact]
    public async Task TheCode_IsNeverWrittenToTheLog()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();
        var made = await MakeCodeAsync(server, tokens);
        var code = CodeOf(made);
        await PairOkAsync(server, code);
        await PairAsync(server, code); // a refused try is logged too
        await PairAsync(server, "not-a-real-code-12345");

        var log = await server.ReadLogAsync();

        Assert.Contains("Pairing code", log); // it did write about it...
        Assert.Contains("paired new device", log);
        Assert.Contains("Pairing refused", log);
        Assert.DoesNotContain(code, log); // ...but never the code
        Assert.DoesNotContain(made.PairingLink, log);
        Assert.DoesNotContain("not-a-real-code-12345", log);
        Assert.DoesNotContain(tokens.RefreshToken, log);
    }

    [Theory]
    [InlineData("")] // an empty code is a bad request (the body check), see the next test
    [InlineData("tooshort")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAA")] // the right shape, but no such code
    [InlineData("AAAAAAAAAAAAAAAAAAAAA/")]
    public async Task AWrongCode_IsNotValid(string code)
    {
        await using var server = NewServer();
        await server.SetupAsync();

        var response = await PairAsync(server, code);

        Assert.Equal(code.Length == 0 ? HttpStatusCode.BadRequest : HttpStatusCode.Unauthorized, response.StatusCode);
        if (code.Length > 0)
        {
            Assert.Equal("This code is not valid.", await ProblemTitleAsync(response));
        }
    }

    [Fact]
    public async Task ACodeOfALockedAccount_IsNotValid()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();
        var code = CodeOf(await MakeCodeAsync(server, tokens));
        await server.WithDatabaseAsync(async (_, services) =>
        {
            var users = services.GetRequiredService<UserManager<AppUser>>();
            var admin = (await users.FindByNameAsync(ApiTestServer.MemberName))!;
            await users.SetLockoutEndDateAsync(admin, DateTimeOffset.MaxValue);
            return 0;
        });

        var response = await PairAsync(server, code);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("This code is not valid.", await ProblemTitleAsync(response)); // the same words as for an unknown code
    }

    [Fact]
    public async Task APhoneWithoutAName_IsRefused()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();
        var code = CodeOf(await MakeCodeAsync(server, tokens));

        var response = await PairAsync(server, code, deviceName: "   ");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await PairOkAsync(server, code); // the code was not used up by the refused try
    }

    // ----- The state of a code (the web page asks while it waits) -----

    [Fact]
    public async Task TheStatus_ChangesFromWaitingToUsed_AndNamesThePhone()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();
        var made = await MakeCodeAsync(server, tokens);

        var paired = await PairOkAsync(server, CodeOf(made), "Galaxy S21 FE");

        var status = await StatusAsync(server, tokens, made.Id);
        Assert.Equal(PairingCodeStates.Used, status.State);
        Assert.Equal("Galaxy S21 FE", status.DeviceName);
        var me = (await (await server.GetAsync("/api/v1/auth/me", paired.Tokens.AccessToken)).Content.ReadFromJsonAsync<CurrentUserResponse>())!;
        Assert.Equal(me.DeviceId, status.DeviceId);
    }

    [Fact]
    public async Task AnotherPersonsCode_LooksLikeNoCode()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAsync();
        await server.CreateUserAsync("other", "another long password");
        var other = (await (await server.LoginAsync("other", "another long password")).Content.ReadFromJsonAsync<TokenResponse>())!;
        var adminsCode = await MakeCodeAsync(server, admin);

        var status = await SendAsync(server, HttpMethod.Get, $"/api/v1/devices/pairing-codes/{adminsCode.Id}", other.AccessToken);
        var cancel = await SendAsync(server, HttpMethod.Delete, $"/api/v1/devices/pairing-codes/{adminsCode.Id}", other.AccessToken);

        Assert.Equal(HttpStatusCode.NotFound, status.StatusCode); // even the admin's code is not visible to another person
        Assert.Equal(HttpStatusCode.NotFound, cancel.StatusCode);
        Assert.Equal(PairingCodeStates.Waiting, (await StatusAsync(server, admin, adminsCode.Id)).State); // and it was not cancelled
    }

    [Fact]
    public async Task TheStatusAndCancel_NeedALogin()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();
        var made = await MakeCodeAsync(server, tokens);

        var status = await SendAsync(server, HttpMethod.Get, $"/api/v1/devices/pairing-codes/{made.Id}");
        var cancel = await SendAsync(server, HttpMethod.Delete, $"/api/v1/devices/pairing-codes/{made.Id}");

        Assert.Equal(HttpStatusCode.Unauthorized, status.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, cancel.StatusCode);
    }

    [Fact]
    public async Task OldRows_AreDeleted_WhenANewCodeIsMade()
    {
        await using var server = NewServer();
        await server.SetupAsync();
        var first = await MakeCodeAsync(server, await server.LoginOkAsync());
        server.Clock.Advance(TimeSpan.FromDays(2));
        var tokens = await server.LoginOkAsync(); // the old access token ended long ago

        await MakeCodeAsync(server, tokens);

        var rows = await server.WithDatabaseAsync((db, _) => db.PairingCodes.AsNoTracking().ToListAsync());
        Assert.Single(rows);
        Assert.DoesNotContain(rows, r => r.Id == first.Id);
    }

    // ----- "That was not me" -----

    [Fact]
    public async Task ThatWasNotMe_LogsThePairedPhoneOutAtOnce()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();
        var made = await MakeCodeAsync(server, tokens);
        var paired = await PairOkAsync(server, CodeOf(made));
        var deviceId = (await StatusAsync(server, tokens, made.Id)).DeviceId!.Value;

        var response = await SendAsync(server, HttpMethod.Delete, $"/api/v1/devices/{deviceId}", tokens.AccessToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.RefreshAsync(paired.Tokens.RefreshToken)).StatusCode);
        // The browser that did it stays logged in.
        Assert.Equal(HttpStatusCode.OK, (await server.RefreshAsync(tokens.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task ThatWasNotMe_OnAnotherPersonsDevice_Gives404_AndLogsNobodyOut()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAsync();
        await server.CreateUserAsync("other", "another long password");
        var other = (await (await server.LoginAsync("other", "another long password")).Content.ReadFromJsonAsync<TokenResponse>())!;
        var made = await MakeCodeAsync(server, admin);
        var paired = await PairOkAsync(server, CodeOf(made));
        var adminsDevice = (await StatusAsync(server, admin, made.Id)).DeviceId!.Value;

        var response = await SendAsync(server, HttpMethod.Delete, $"/api/v1/devices/{adminsDevice}", other.AccessToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await server.RefreshAsync(paired.Tokens.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task ThatWasNotMe_OnAnUnknownDevice_Gives404()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();

        var response = await SendAsync(server, HttpMethod.Delete, $"/api/v1/devices/{Guid.NewGuid()}", tokens.AccessToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task ThatWasNotMe_NeedsALogin()
    {
        await using var server = NewServer();
        var tokens = await server.SetupAndLoginAsync();

        var response = await SendAsync(server, HttpMethod.Delete, $"/api/v1/devices/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
