using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Invites;
using PhotoLibrary.Core.Auth;
using static PhotoLibrary.Server.Tests.Invites.InviteTestKit;

namespace PhotoLibrary.Server.Tests.Invites;

/// <summary>Invites: the admin makes one, a new family member trades it for an account (task 4.6b).</summary>
public sealed class InviteEndpointTests
{
    // ---- making, listing, cancelling (admin only)

    [Fact]
    public async Task TheAdmin_CanMakeAnInvite_WithALabel()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();

        var made = await MakeInviteAsync(server, admin, "Mum");

        Assert.NotEqual(Guid.Empty, made.Id);
        Assert.Contains("/invite#v=1&id=", made.InviteLink);
        Assert.Equal(["http://192.168.1.20:5080"], made.Addresses);
        var list = await ListAsync(server, admin);
        var item = Assert.Single(list);
        Assert.Equal("Mum", item.Label);
        Assert.Equal(InviteStates.Waiting, item.State);
    }

    [Fact]
    public async Task AnInvite_WithAnEmptyObject_IsFine()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();

        var response = await SendAsync(server, HttpMethod.Post, "/api/v1/admin/invites", admin.AccessToken, new { });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task ALabel_IsTrimmed_AndTooLongOnesAreRefused()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();

        await MakeInviteAsync(server, admin, "  Mum  ");
        var tooLong = await CreateInviteAsync(server, admin, new string('x', 41));

        Assert.Equal("Mum", Assert.Single(await ListAsync(server, admin)).Label);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
    }

    [Fact]
    public async Task SeveralInvites_CanBeOpenAtTheSameTime()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var first = await MakeInviteAsync(server, admin, "Mum");
        var second = await MakeInviteAsync(server, admin, "Dad");

        var list = await ListAsync(server, admin);

        Assert.Equal(2, list.Count(i => i.State == InviteStates.Waiting));
        Assert.Equal(HttpStatusCode.OK, (await PeekAsync(server, CodeOf(first))).StatusCode); // the newer one did not cancel the older one
        Assert.Equal(HttpStatusCode.OK, (await PeekAsync(server, CodeOf(second))).StatusCode);
    }

    [Fact]
    public async Task OnlyTheAdmin_CanMakeListOrCancelInvites()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);
        await AcceptOkAsync(server, CodeOf(made), "anna");
        var member = await (await server.LoginAsync("anna", GoodPassword)).Content.ReadFromJsonAsync<TokenResponse>();
        var other = await MakeInviteAsync(server, admin);

        Assert.Equal(HttpStatusCode.Forbidden, (await CreateInviteAsync(server, member!)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(server, HttpMethod.Get, "/api/v1/admin/invites", member!.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CancelAsync(server, member, other.Id)).StatusCode);
    }

    [Fact]
    public async Task WithoutALogin_InvitesCannotBeMadeListedOrCancelled()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(server, HttpMethod.Post, "/api/v1/admin/invites", body: new InviteCreateRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(server, HttpMethod.Get, "/api/v1/admin/invites")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(server, HttpMethod.Delete, $"/api/v1/admin/invites/{made.Id}")).StatusCode);
    }

    [Fact]
    public async Task TheList_NeverHoldsTheCode()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin, "Mum");

        var response = await SendAsync(server, HttpMethod.Get, "/api/v1/admin/invites", admin.AccessToken);
        var text = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain(CodeOf(made), text);
        Assert.DoesNotContain("invite#", text);
    }

    [Fact]
    public async Task TheList_ShowsEveryState_AndWhoUsedIt()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var used = await MakeInviteAsync(server, admin, "used");
        var cancelled = await MakeInviteAsync(server, admin, "cancelled");
        await MakeInviteAsync(server, admin, "waiting");
        await AcceptOkAsync(server, CodeOf(used), "anna");
        await CancelAsync(server, admin, cancelled.Id);
        server.Clock.Advance(TimeSpan.FromMinutes(61));
        var later = await MakeInviteAsync(server, await server.LoginAdminOkAsync(), "later");

        var list = await ListAsync(server, await server.LoginAdminOkAsync());

        Assert.Equal(InviteStates.Used, list.Single(i => i.Label == "used").State);
        Assert.Equal("anna", list.Single(i => i.Label == "used").UsedByUserName);
        Assert.Equal(InviteStates.Cancelled, list.Single(i => i.Label == "cancelled").State);
        Assert.Equal(InviteStates.Expired, list.Single(i => i.Label == "waiting").State);
        Assert.Equal(InviteStates.Waiting, list.Single(i => i.Label == "later").State);
        Assert.Equal(later.Id, list[0].Id); // newest first
    }

    [Fact]
    public async Task Cancel_StopsTheInvite_AndCancellingAgainIsFine()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);

        Assert.Equal(HttpStatusCode.NoContent, (await CancelAsync(server, admin, made.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await CancelAsync(server, admin, made.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CancelAsync(server, admin, Guid.NewGuid())).StatusCode);
    }

    [Fact]
    public async Task Cancel_OfAnInviteThatWasUsed_Gives409()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);
        await AcceptOkAsync(server, CodeOf(made));

        var response = await CancelAsync(server, admin, made.Id);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("This invite was already used.", await ProblemTitleAsync(response));
    }

    [Fact]
    public async Task InvitesMoreThan30DaysOver_AreRemoved_WhenANewOneIsMade()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        await MakeInviteAsync(server, admin, "old");
        server.Clock.Advance(TimeSpan.FromDays(31));

        await MakeInviteAsync(server, await server.LoginAdminOkAsync(), "new");

        var list = await ListAsync(server, await server.LoginAdminOkAsync());
        Assert.Equal("new", Assert.Single(list).Label);
    }

    [Fact]
    public async Task AnInvite_WorksForTheConfiguredTime()
    {
        await using var server = NewServer(new Dictionary<string, string?> { ["Auth:InviteMinutes"] = "120" });
        var admin = await server.SetupAndLoginAdminAsync();

        var made = await MakeInviteAsync(server, admin);

        Assert.Equal(server.Clock.GetUtcNow().AddMinutes(120), made.ExpiresAtUtc);
    }

    [Fact]
    public async Task TheDefaultTime_IsSixtyMinutes()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();

        var made = await MakeInviteAsync(server, admin);

        Assert.Equal(server.Clock.GetUtcNow().AddMinutes(60), made.ExpiresAtUtc);
    }

    // ---- the link

    [Fact]
    public async Task InviteLink_HasNoPasswordOrLocalhost()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();

        var made = await MakeInviteAsync(server, admin, host: "localhost:5080"); // the admin's browser is on the server PC itself

        Assert.StartsWith("http://192.168.1.20:5080/invite#v=1&id=", made.InviteLink);
        Assert.DoesNotContain("localhost", made.InviteLink);
        Assert.DoesNotContain("127.0.0.1", made.InviteLink);
        Assert.DoesNotContain(ApiTestServerNames.AdminPassword, made.InviteLink);
        Assert.DoesNotContain("admin", made.InviteLink);
    }

    [Fact]
    public async Task TheCode_IsInThePartAfterTheHash_AndIs22Characters()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();

        var made = await MakeInviteAsync(server, admin);

        Assert.Equal(PairingCodeGenerator.CodeLength, CodeOf(made).Length);
        Assert.DoesNotContain(CodeOf(made), made.InviteLink[..made.InviteLink.IndexOf('#')]); // a browser never sends the part after "#"
    }

    // ---- peek

    [Fact]
    public async Task Peek_GivesTheServerNameTheEndTimeAndThePasswordLength()
    {
        await using var server = NewServer();
        Assert.Equal(HttpStatusCode.Created, (await server.SetupAsync(serverName: "Home PC")).StatusCode);
        var admin = await server.LoginAdminOkAsync();
        var made = await MakeInviteAsync(server, admin);

        var response = await PeekAsync(server, CodeOf(made));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var peek = (await response.Content.ReadFromJsonAsync<InvitePeekResponse>())!;
        Assert.Equal("Home PC", peek.ServerName);
        Assert.Equal(made.ExpiresAtUtc, peek.ExpiresAtUtc);
        Assert.Equal(8, peek.MinPasswordLength);
    }

    [Fact]
    public async Task Peek_ChangesNothing()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);
        var before = await SnapshotAsync(server);

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await PeekAsync(server, CodeOf(made))).StatusCode);
        }
        await PeekAsync(server, "AAAAAAAAAAAAAAAAAAAAAA");

        Assert.Equal(before, await SnapshotAsync(server));
        Assert.Equal(InviteStates.Waiting, Assert.Single(await ListAsync(server, admin)).State); // and the invite still works
        await AcceptOkAsync(server, CodeOf(made));
    }

    [Theory]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAA")] // the right shape, no such invite
    [InlineData("short")]
    [InlineData("has spaces in it 1234")]
    public async Task Peek_OfACodeThatIsNotAnInvite_SaysNotValid(string code)
    {
        await using var server = NewServer();
        await server.SetupAsync();

        var response = await PeekAsync(server, code);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("This invite is not valid.", await ProblemTitleAsync(response));
    }

    [Fact]
    public async Task Peek_SaysUsed_Expired_AndCancelled_InPlainWords()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var used = await MakeInviteAsync(server, admin);
        var cancelled = await MakeInviteAsync(server, admin);
        var expires = await MakeInviteAsync(server, admin);
        await AcceptOkAsync(server, CodeOf(used));
        await CancelAsync(server, admin, cancelled.Id);
        server.Clock.Advance(TimeSpan.FromMinutes(61));

        Assert.Equal("This invite was already used.", await ProblemTitleAsync(await PeekAsync(server, CodeOf(used))));
        Assert.Equal("This invite was cancelled.", await ProblemTitleAsync(await PeekAsync(server, CodeOf(cancelled))));
        Assert.Equal("This invite has expired.", await ProblemTitleAsync(await PeekAsync(server, CodeOf(expires))));
    }

    // ---- accept

    [Fact]
    public async Task Invite_WorksOnce()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);

        await AcceptOkAsync(server, CodeOf(made), "anna");
        var second = await AcceptAsync(server, CodeOf(made), "berta");

        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
        Assert.Equal("This invite was already used.", await ProblemTitleAsync(second));
        Assert.Equal(0, await CountUsersAsync(server, "berta"));
    }

    [Fact]
    public async Task TwoPhones_SameInvite_OnlyOneWins()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);
        var code = CodeOf(made);

        var answers = await Task.WhenAll(
            AcceptAsync(server, code, "anna", deviceName: "Phone A"),
            AcceptAsync(server, code, "berta", deviceName: "Phone B"),
            AcceptAsync(server, code, "carla", deviceName: "Phone C"));

        Assert.Equal(1, answers.Count(a => a.StatusCode == HttpStatusCode.OK));
        Assert.Equal(2, answers.Count(a => a.StatusCode == HttpStatusCode.Unauthorized));
        var members = await server.WithDatabaseAsync(async (db, _) =>
            await db.Users.CountAsync(u => u.UserName == "anna" || u.UserName == "berta" || u.UserName == "carla"));
        Assert.Equal(1, members); // exactly ONE account was made
    }

    [Fact]
    public async Task ExpiredInvite_IsRefused()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);
        server.Clock.Advance(TimeSpan.FromMinutes(60)); // exactly at the end counts as over

        var response = await AcceptAsync(server, CodeOf(made));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("This invite has expired.", await ProblemTitleAsync(response));
        Assert.Equal(0, await CountUsersAsync(server, "anna"));
    }

    [Fact]
    public async Task AnInvite_StillWorks_JustBeforeItEnds()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);
        server.Clock.Advance(TimeSpan.FromMinutes(59));

        await AcceptOkAsync(server, CodeOf(made));
    }

    [Fact]
    public async Task CancelledInvite_IsRefused()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);
        await CancelAsync(server, admin, made.Id);

        var response = await AcceptAsync(server, CodeOf(made));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("This invite was cancelled.", await ProblemTitleAsync(response));
        Assert.Equal(0, await CountUsersAsync(server, "anna"));
    }

    [Fact]
    public async Task Accept_WithACodeThatIsNotAnInvite_IsRefused_AndMakesNoAccount()
    {
        await using var server = NewServer();
        await server.SetupAsync();

        var response = await AcceptAsync(server, "AAAAAAAAAAAAAAAAAAAAAA");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("This invite is not valid.", await ProblemTitleAsync(response));
        Assert.Equal(0, await CountUsersAsync(server, "anna"));
    }

    [Fact]
    public async Task APairingCode_IsNotAnInvite()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAsync();
        var pairing = await PhotoLibrary.Server.Tests.Devices.PairingTestKit.MakeCodeAsync(server, admin);

        var response = await AcceptAsync(server, PhotoLibrary.Server.Tests.Devices.PairingTestKit.CodeOf(pairing));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await CountUsersAsync(server, "anna"));
    }

    [Fact]
    public async Task Accept_MakesAMemberNotAnAdmin()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);

        await AcceptOkAsync(server, CodeOf(made), "anna");

        var roles = await server.WithDatabaseAsync(async (db, _) =>
            await (from ur in db.UserRoles
                   join r in db.Roles on ur.RoleId equals r.Id
                   join u in db.Users on ur.UserId equals u.Id
                   where u.UserName == "anna"
                   select r.Name).ToListAsync());
        Assert.Equal(["User"], roles);
    }

    [Fact]
    public async Task Accept_TheTokenOfTheNewMember_SaysUser_NotAdmin()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);

        var paired = await AcceptOkAsync(server, CodeOf(made), "anna");
        var me = await (await server.GetMeAsync(paired.Tokens.AccessToken)).Content.ReadFromJsonAsync<CurrentUserResponse>();

        Assert.Equal("anna", me!.UserName);
        Assert.Equal(Roles.User, me.Role);
        Assert.Equal(HttpStatusCode.Forbidden, (await server.GetAsync("/api/v1/admin/library-report", paired.Tokens.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task Accept_LogsThePhoneIn()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);

        var paired = await AcceptOkAsync(server, CodeOf(made), "anna", deviceName: "  Pixel 8 ");

        Assert.Equal("anna", paired.UserName);
        Assert.Equal(HttpStatusCode.OK, (await server.GetMeAsync(paired.Tokens.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await server.RefreshAsync(paired.Tokens.RefreshToken)).StatusCode); // a normal device
        Assert.Equal(HttpStatusCode.OK, (await server.LoginAsync("anna", GoodPassword)).StatusCode); // and the password works
        var device = await server.WithDatabaseAsync(async (db, _) => await db.Devices.SingleAsync(d => d.Name == "Pixel 8"));
        Assert.Equal(await server.GetUserIdAsync("anna"), device.UserId);
    }

    [Fact]
    public async Task Accept_WritesCreatedAtAndLastSeen()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);
        server.Clock.Advance(TimeSpan.FromMinutes(5));
        var now = server.Clock.GetUtcNow().UtcDateTime;

        await AcceptOkAsync(server, CodeOf(made), "anna");

        var (createdAt, lastSeen, usedBy) = await server.WithDatabaseAsync(async (db, _) =>
        {
            var user = await db.Users.SingleAsync(u => u.UserName == "anna");
            var device = await db.Devices.SingleAsync(d => d.UserId == user.Id);
            var invite = await db.Invites.SingleAsync();
            return (user.CreatedAtUtc, device.LastSeenUtc, invite.UsedByUserId == user.Id);
        });
        Assert.Equal(now, createdAt);
        Assert.Equal(now, lastSeen);
        Assert.True(usedBy);
    }

    [Fact]
    public async Task TheNewMember_StartsWithNoPhotosAndNoQuota()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);
        var paired = await AcceptOkAsync(server, CodeOf(made), "anna");

        var months = await server.GetAsync("/api/v1/timeline/buckets", paired.Tokens.AccessToken);

        Assert.Equal(HttpStatusCode.OK, months.StatusCode);
        var quota = await server.WithDatabaseAsync(async (db, _) => (await db.Users.SingleAsync(u => u.UserName == "anna")).QuotaBytes);
        Assert.Null(quota);
    }

    [Fact]
    public async Task Accept_NameTaken_SaysSo()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        await AcceptOkAsync(server, CodeOf(await MakeInviteAsync(server, admin)), "Anna");
        var second = await MakeInviteAsync(server, admin);

        var response = await AcceptAsync(server, CodeOf(second), "ANNA");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("This name is already taken. Choose another name.", await FieldErrorAsync(response, "userName"));
        Assert.Equal(InviteStates.Waiting, (await ListAsync(server, admin)).Single(i => i.Id == second.Id).State); // not used up
    }

    [Fact]
    public async Task Accept_NameWithTheSameFolder_IsRefused()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        await AcceptOkAsync(server, CodeOf(await MakeInviteAsync(server, admin)), "Anna B"); // folder "anna_b"
        var second = await MakeInviteAsync(server, admin);

        var response = await AcceptAsync(server, CodeOf(second), "anna_b");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("This name is too close to the name of another account. Choose another name.", await FieldErrorAsync(response, "userName"));
        Assert.Equal(0, await CountUsersAsync(server, "anna_b"));
    }

    [Fact]
    public async Task Accept_AdminsName_IsRefused()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);

        var response = await AcceptAsync(server, CodeOf(made), "Admin");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("This name cannot be used. Choose another name.", await FieldErrorAsync(response, "userName"));
    }

    [Theory]
    [InlineData("ab", "at least 3")]
    [InlineData("a name that is much too long for an account", "at most 32")]
    [InlineData("anna/../x", "Use only the letters")]
    [InlineData("   ", "at least 3")]
    public async Task Accept_BadName_SaysWhy_AndTheInviteStaysUnused(string name, string words)
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);

        var response = await AcceptAsync(server, CodeOf(made), name);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(words, await FieldErrorAsync(response, "userName"));
        Assert.Equal(InviteStates.Waiting, Assert.Single(await ListAsync(server, admin)).State);
    }

    [Fact]
    public async Task Accept_ShortPassword_IsRefused_AndInviteStaysUnused()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);

        var response = await AcceptAsync(server, CodeOf(made), "anna", "short");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("at least 8", await FieldErrorAsync(response, "password"));
        Assert.Equal(0, await CountUsersAsync(server, "anna"));
        Assert.Equal(InviteStates.Waiting, Assert.Single(await ListAsync(server, admin)).State);
        await AcceptOkAsync(server, CodeOf(made), "anna"); // the same invite works with a good password
    }

    [Fact]
    public async Task Accept_ADeviceNameIsRequired()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin);

        var response = await AcceptAsync(server, CodeOf(made), deviceName: "");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(InviteStates.Waiting, Assert.Single(await ListAsync(server, admin)).State);
    }

    // ---- secrets

    [Fact]
    public async Task InviteCode_IsNeverStored()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin, "Mum");
        var code = CodeOf(made);
        await AcceptOkAsync(server, code);

        var row = await server.WithDatabaseAsync(async (db, _) => await db.Invites.AsNoTracking().SingleAsync());

        Assert.Equal(PairingCodeGenerator.Hash(code), row.CodeHash);
        Assert.Equal(64, row.CodeHash.Length);
        Assert.All(new[] { row.CodeHash, row.Label, row.Id.ToString() }, text => Assert.DoesNotContain(code, text));
        var file = Path.Combine(server.StorageRoot, "data");
        foreach (var path in Directory.EnumerateFiles(file, "library.db*"))
        {
            // The database file itself holds no copy of the code either (SQLite keeps text as it is).
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            Assert.DoesNotContain(code, System.Text.Encoding.UTF8.GetString(memory.ToArray()));
        }
    }

    [Fact]
    public async Task InviteCode_IsNeverInTheLog()
    {
        await using var server = NewServer();
        var admin = await server.SetupAndLoginAdminAsync();
        var made = await MakeInviteAsync(server, admin, "Mum");
        var code = CodeOf(made);
        await PeekAsync(server, code);
        await AcceptAsync(server, code, "ab"); // refused
        await AcceptOkAsync(server, code, "anna");
        await AcceptAsync(server, code, "berta"); // refused: used
        await PeekAsync(server, "SECRETthatMUSTnotBELOGGED"[..22]);
        await CancelAsync(server, admin, made.Id);

        var log = await server.ReadLogAsync();

        Assert.DoesNotContain(code, log);
        Assert.DoesNotContain("SECRETthatMUSTnotBELOGGED"[..22], log);
        Assert.DoesNotContain(GoodPassword, log);
        Assert.Contains("Admin 'admin' made invite", log);
        Assert.Contains("used: new member 'anna'", log);
    }

    // ---- helpers

    private static Task<int> CountUsersAsync(PhotoLibrary.Server.Tests.Auth.ApiTestServer server, string userName) =>
        server.WithDatabaseAsync(async (db, _) => await db.Users.CountAsync(u => u.UserName == userName));

    /// <summary>Everything an invite look-up must not change: the invites, the accounts, the devices and the tokens.</summary>
    private static Task<string> SnapshotAsync(PhotoLibrary.Server.Tests.Auth.ApiTestServer server) =>
        server.WithDatabaseAsync(async (db, _) =>
        {
            var invites = await db.Invites.AsNoTracking().OrderBy(i => i.Id).Select(i => $"{i.Id}|{i.UsedAtUtc}|{i.CancelledAtUtc}|{i.UsedByUserId}").ToListAsync();
            var users = await db.Users.CountAsync();
            var devices = await db.Devices.CountAsync();
            var tokens = await db.RefreshTokens.CountAsync();
            return string.Join(";", invites) + $"/{users}/{devices}/{tokens}";
        });

    private static class ApiTestServerNames
    {
        public const string AdminPassword = PhotoLibrary.Server.Tests.Auth.ApiTestServer.AdminPassword;
    }
}
