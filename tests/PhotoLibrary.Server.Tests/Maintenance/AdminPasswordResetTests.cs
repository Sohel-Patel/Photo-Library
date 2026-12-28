using System.Net;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Server.Maintenance;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Tests.Database;

namespace PhotoLibrary.Server.Tests.Maintenance;

/// <summary>
/// Task 4.10d: <c>reset-admin-password</c>, run in this test process on a real library made by a test server. Every run has its own
/// <c>--ConfigFile</c> in a temp folder, so the real config file of this PC is never read.
/// </summary>
public class AdminPasswordResetTests
{
    private const string NewPassword = ResetLibrary.NewPassword;

    [Fact]
    public async Task Reset_ShowsTheAdminName_AndSetsTheNewPassword()
    {
        await using var library = await ResetLibrary.CreateAsync();
        var console = new FakeResetConsole(NewPassword, NewPassword);

        var exit = await library.RunAsync(console);

        Assert.Equal(AdminPasswordReset.Done, exit);
        Assert.Contains($"The admin account is:  {ApiTestServer.AdminName}", console.Output);
        Assert.DoesNotContain("Windows service", console.Output, StringComparison.Ordinal); // --ConfigFile names another file than the installed server's
        Assert.Contains("http://localhost:5555/", console.Output, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, (await library.Server!.LoginAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await library.Server.LoginAsync(password: NewPassword)).StatusCode);
    }

    [Fact]
    public async Task Reset_WhileTheServerRuns_OldAdminTokenIsRefusedWithinTheRefreshTime()
    {
        await using var library = await ResetLibrary.CreateAsync();
        var server = library.Server!;
        var admin = await server.LoginAdminOkAsync();
        Assert.Equal(HttpStatusCode.OK, (await server.GetMeAsync(admin.AccessToken)).StatusCode);

        Assert.Equal(AdminPasswordReset.Done, await library.RunAsync(new FakeResetConsole(NewPassword, NewPassword)));

        Assert.Equal(HttpStatusCode.Unauthorized, (await server.RefreshAsync(admin.RefreshToken)).StatusCode); // at once
        server.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.GetMeAsync(admin.AccessToken)).StatusCode); // within the refresh time
    }

    [Fact]
    public async Task Reset_WhileTheServerIsStopped_Works()
    {
        await using var library = await ResetLibrary.CreateAsync();
        await library.StopServerAsync();
        var machine = new FakeResetMachine { State = "stopped" };

        var console = new FakeResetConsole(NewPassword, NewPassword);
        Assert.Equal(AdminPasswordReset.Done, await library.RunAsync(console, machine));

        await using var again = new ApiTestServer(storageRoot: library.StorageRoot);
        Assert.Equal(HttpStatusCode.OK, (await again.LoginAsync(password: NewPassword)).StatusCode);
    }

    [Fact]
    public void ServiceLine_SaysRunningStoppedOrNotInstalled()
    {
        Assert.Equal("The server (Windows service) is running. You do not need to stop it.", ResetTexts.ServiceLine("running"));
        Assert.Equal("The server (Windows service) is stopped.", ResetTexts.ServiceLine("stopped"));
        Assert.Equal("The server is not installed as a Windows service on this PC.", ResetTexts.ServiceLine(null));
    }

    [Fact]
    public async Task Reset_ChangesNothingElse()
    {
        await using var library = await ResetLibrary.CreateAsync();
        var member = await library.Server!.LoginOkAsync();
        await library.StopServerAsync();
        var before = await SnapshotAsync(library);

        Assert.Equal(AdminPasswordReset.Done, await library.RunAsync(new FakeResetConsole(NewPassword, NewPassword)));

        Assert.Equal(before, await SnapshotAsync(library));
        await using var again = new ApiTestServer(storageRoot: library.StorageRoot);
        Assert.Equal(HttpStatusCode.OK, (await again.RefreshAsync(member.RefreshToken)).StatusCode); // the member is still logged in
    }

    [Fact]
    public async Task Reset_TwoPasswordsThatDiffer_AreAskedAgain()
    {
        await using var library = await ResetLibrary.CreateAsync();
        var console = new FakeResetConsole(NewPassword, "something else", NewPassword, NewPassword);

        Assert.Equal(AdminPasswordReset.Done, await library.RunAsync(console));

        Assert.Contains("The two passwords are not the same. Try again.", console.Output, StringComparison.Ordinal);
        Assert.Equal(4, console.HiddenReads);
    }

    [Fact]
    public async Task Reset_TooShortPassword_IsRefusedWithTheRule()
    {
        await using var library = await ResetLibrary.CreateAsync();
        var console = new FakeResetConsole("short", "short", NewPassword, NewPassword);

        Assert.Equal(AdminPasswordReset.Done, await library.RunAsync(console));

        Assert.Contains("at least 8 characters", console.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reset_ThreeBadTries_EndWithNothingChanged()
    {
        await using var library = await ResetLibrary.CreateAsync();
        var console = new FakeResetConsole("short", "short", "a", "b", "tiny", "tiny");

        Assert.Equal(AdminPasswordReset.NotChanged, await library.RunAsync(console));

        Assert.Contains("Nothing was changed.", console.Output, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await library.Server!.LoginAsync()).StatusCode); // the old password still works
    }

    [Fact]
    public async Task Reset_EndOfInput_IsCancelled()
    {
        await using var library = await ResetLibrary.CreateAsync();
        var console = new FakeResetConsole(NewPassword); // the second password never comes (like Ctrl+Z)

        Assert.Equal(AdminPasswordReset.NotChanged, await library.RunAsync(console));

        Assert.Contains(ResetTexts.Cancelled, console.Output, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await library.Server!.LoginAsync()).StatusCode);
    }

    [Fact]
    public async Task Reset_PasswordIsNeverInTheLogOrTheEventLog()
    {
        await using var library = await ResetLibrary.CreateAsync();
        var machine = new FakeResetMachine();

        Assert.Equal(AdminPasswordReset.Done, await library.RunAsync(new FakeResetConsole(NewPassword, NewPassword), machine));

        var logFile = Assert.Single(Directory.GetFiles(Path.Combine(library.StorageRoot, "logs"), "admin-reset-*.log"));
        var log = await File.ReadAllTextAsync(logFile);
        var eventLine = Assert.Single(machine.EventLog);
        Assert.Contains($"The admin password of '{ApiTestServer.AdminName}' was reset on this PC by the Windows user 'PC\\Owner'", log, StringComparison.Ordinal);
        Assert.Contains("was reset on this PC", eventLine, StringComparison.Ordinal);
        Assert.DoesNotContain(NewPassword, log, StringComparison.Ordinal);
        Assert.DoesNotContain(NewPassword, eventLine, StringComparison.Ordinal);
        Assert.DoesNotContain(NewPassword, await library.Server!.ReadLogAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reset_WithoutAdministrator_ChangesNothing_AndSaysWhy()
    {
        await using var library = await ResetLibrary.CreateAsync();
        var refused = new FakeResetMachine { IsAdministrator = false, AdministratorWindowStarts = false };
        var console = new FakeResetConsole(NewPassword, NewPassword);

        Assert.Equal(AdminPasswordReset.NotAdministrator, await library.RunAsync(console, refused));
        Assert.Contains(ResetTexts.NotAdministrator, console.Output, StringComparison.Ordinal);
        Assert.Equal(0, console.HiddenReads);

        var accepted = new FakeResetMachine { IsAdministrator = false, AdministratorWindowStarts = true };
        Assert.Equal(AdminPasswordReset.HandedToAdministratorWindow, await library.RunAsync(new FakeResetConsole(), accepted));
        Assert.Contains("--ConfigFile", Assert.Single(accepted.AdministratorStarts)); // the new window gets the same arguments

        Assert.Equal(HttpStatusCode.OK, (await library.Server!.LoginAsync()).StatusCode);
    }

    [Fact]
    public async Task Reset_WithoutAdministrator_FromAPipe_NeverAsksForAdministrator()
    {
        await using var library = await ResetLibrary.CreateAsync();
        var machine = new FakeResetMachine { IsAdministrator = false, AdministratorWindowStarts = true };

        var exit = await library.RunAsync(new FakeResetConsole(NewPassword, NewPassword) { IsInteractive = false }, machine);

        Assert.Equal(AdminPasswordReset.NotAdministrator, exit);
        Assert.Empty(machine.AdministratorStarts); // no UAC prompt for a script or a check
    }

    [Fact]
    public async Task Reset_InputFromAPipe_IsRefused()
    {
        await using var library = await ResetLibrary.CreateAsync();
        var console = new FakeResetConsole(NewPassword, NewPassword) { IsInteractive = false };

        Assert.Equal(AdminPasswordReset.NotChanged, await library.RunAsync(console));

        Assert.Contains(ResetTexts.NotInteractive, console.Output, StringComparison.Ordinal);
        Assert.Equal(0, console.HiddenReads);
    }

    [Fact]
    public async Task Reset_PretendAdministrator_IsRefusedOutsideTheChecksFolder()
    {
        await using var library = await ResetLibrary.CreateAsync(); // in %TEMP%, not in a ".local" folder
        var console = new FakeResetConsole(NewPassword, NewPassword) { IsInteractive = false };

        var exit = await library.RunAsync(console, new FakeResetMachine { IsAdministrator = false }, AdminPasswordReset.PretendAdministratorSwitch);

        Assert.Equal(AdminPasswordReset.NotChanged, exit);
        Assert.Equal(HttpStatusCode.OK, (await library.Server!.LoginAsync()).StatusCode);
    }

    [Fact]
    public void PretendAdministrator_IsLeftOutOfReleaseBuilds()
    {
        var code = PhotoLibrary.Server.Tests.WindowsService.RepoFiles.Read("src", "PhotoLibrary.Server", "Maintenance", "AdminPasswordReset.cs");
        var method = code[code.IndexOf("private static bool PretendIsAllowed", StringComparison.Ordinal)..];
        method = method[..method.IndexOf("#endif", StringComparison.Ordinal)];

        Assert.Contains("#if DEBUG", method, StringComparison.Ordinal);
        Assert.Contains("#else", method, StringComparison.Ordinal);
        Assert.EndsWith("return false; // a Release build (the installer's) never pretends", method[..method.LastIndexOf('\n')].TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reset_LibraryFolderMissing_SaysLibraryNotFound_AndCreatesNoFolder()
    {
        await using var library = await ResetLibrary.CreateAsync();
        var missing = Path.Combine(library.Folder, "unplugged-disk");
        await library.WriteConfigAsync(missing);
        var console = new FakeResetConsole(NewPassword, NewPassword);

        Assert.Equal(AdminPasswordReset.LibraryProblem, await library.RunAsync(console));

        Assert.Contains("Your photo library was not found", console.Output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(missing));
        Assert.Equal(0, console.HiddenReads);
    }

    [Fact]
    public async Task Reset_DamagedDatabase_SaysDamaged_AndChangesNoByte()
    {
        await using var library = await ResetLibrary.CreateAsync();
        await library.StopServerAsync();
        DeleteWalFiles(library);
        var random = new byte[64 * 1024];
        new Random(4).NextBytes(random);
        await File.WriteAllBytesAsync(library.DatabaseFile, random);
        var console = new FakeResetConsole(NewPassword, NewPassword);

        Assert.Equal(AdminPasswordReset.DatabaseProblem, await library.RunAsync(console));

        Assert.Contains(ResetTexts.Damaged, console.Output, StringComparison.Ordinal);
        Assert.Contains("backups", console.Output, StringComparison.Ordinal);
        Assert.Equal(random, await File.ReadAllBytesAsync(library.DatabaseFile));
        Assert.Equal(0, console.HiddenReads);
    }

    [Fact]
    public async Task Reset_CutOffDatabase_SaysDamaged_AndChangesNoByte()
    {
        await using var library = await ResetLibrary.CreateAsync();
        await library.StopServerAsync();
        DeleteWalFiles(library);
        var whole = await File.ReadAllBytesAsync(library.DatabaseFile);
        var half = whole[..(whole.Length / 2)];
        await File.WriteAllBytesAsync(library.DatabaseFile, half);
        var console = new FakeResetConsole(NewPassword, NewPassword);

        Assert.Equal(AdminPasswordReset.DatabaseProblem, await library.RunAsync(console));

        Assert.Equal(half, await File.ReadAllBytesAsync(library.DatabaseFile));
    }

    [Fact]
    public async Task Reset_DatabaseOfAnOlderServer_AsksToStartTheServerFirst()
    {
        await using var library = await ResetLibrary.CreateAsync();
        await library.StopServerAsync();
        DeleteWalFiles(library);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "library-0.1.0.db"), library.DatabaseFile, overwrite: true);
        var before = await File.ReadAllBytesAsync(library.DatabaseFile);
        var console = new FakeResetConsole(NewPassword, NewPassword);

        Assert.Equal(AdminPasswordReset.NotChanged, await library.RunAsync(console));

        Assert.Contains(ResetTexts.OlderDatabase, console.Output, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllBytesAsync(library.DatabaseFile));
    }

    [Fact]
    public async Task Reset_SetupNotFinished_SaysOpenTheSetupPage()
    {
        await using var library = await ResetLibrary.CreateAsync();
        await library.WriteConfigAsync(storageRoot: null);
        var console = new FakeResetConsole(NewPassword, NewPassword);

        Assert.Equal(AdminPasswordReset.NotChanged, await library.RunAsync(console));

        Assert.Contains(ResetTexts.SetupNotFinished, console.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reset_MakesASafetyCopyFirst()
    {
        await using var library = await ResetLibrary.CreateAsync();
        var backups = Path.Combine(library.StorageRoot, "backups", "db");
        var before = Directory.GetFiles(backups, "library-*.db").Length;

        Assert.Equal(AdminPasswordReset.Done, await library.RunAsync(new FakeResetConsole(NewPassword, NewPassword)));

        Assert.Equal(before + 1, Directory.GetFiles(backups, "library-*.db").Length);
    }

    [Fact]
    public async Task Reset_DatabaseBusy_WaitsThenGivesUpWithNothingChanged()
    {
        await using var library = await ResetLibrary.CreateAsync();
        await using (var blocker = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = library.DatabaseFile, Pooling = false }.ToString()))
        {
            await blocker.OpenAsync();
            await using (var begin = blocker.CreateCommand())
            {
                begin.CommandText = "BEGIN IMMEDIATE;"; // another writer holds the write lock
                await begin.ExecuteNonQueryAsync();
            }

            var console = new FakeResetConsole(NewPassword, NewPassword);
            Assert.Equal(AdminPasswordReset.DatabaseBusy, await library.RunAsync(console));
            Assert.Contains(ResetTexts.Busy, console.Output, StringComparison.Ordinal);

            await using var rollback = blocker.CreateCommand();
            rollback.CommandText = "ROLLBACK;";
            await rollback.ExecuteNonQueryAsync();
        }

        Assert.Equal(HttpStatusCode.OK, (await library.Server!.LoginAsync()).StatusCode); // the old password still works
    }

    [Fact]
    public async Task Reset_DoesNotStartAWebServer()
    {
        await using var library = await ResetLibrary.CreateAsync();
        var port = FreePort();

        Assert.Equal(AdminPasswordReset.Done, await library.RunAsync(new FakeResetConsole(NewPassword, NewPassword), null, "--Port", port.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        using var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start(); // would fail if the reset had left a server on the port
        listener.Stop();
    }

    [Fact]
    public async Task Reset_TwoAdmins_AsksWhichOne()
    {
        await using var library = await ResetLibrary.CreateAsync();
        var secondId = await library.Server!.CreateUserAsync("second-admin", "second admin password");
        await library.Server.WithDatabaseAsync(async (db, _) =>
        {
            var adminRole = await db.Roles.SingleAsync(r => r.Name == PhotoLibrary.Contracts.Auth.Roles.Admin);
            var userRole = await db.Roles.SingleAsync(r => r.Name == PhotoLibrary.Contracts.Auth.Roles.User);
            db.UserRoles.RemoveRange(db.UserRoles.Where(ur => ur.UserId == secondId && ur.RoleId == userRole.Id));
            db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { UserId = secondId, RoleId = adminRole.Id });
            return await db.SaveChangesAsync();
        });
        var console = new FakeResetConsole("2", NewPassword, NewPassword); // the list is sorted by name: 1 admin, 2 second-admin

        Assert.Equal(AdminPasswordReset.Done, await library.RunAsync(console));

        Assert.Contains("There is more than one admin account:", console.Output, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await library.Server.LoginAsync("second-admin", NewPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await library.Server.LoginAsync()).StatusCode); // the first admin is not changed
    }

    [Fact]
    public async Task Reset_NeverUsesTheMachineConfig_InTests()
    {
        await using var library = await ResetLibrary.CreateAsync();

        var arguments = library.Arguments("--Port", "1");

        Assert.Equal(AdminPasswordReset.Command, arguments[0]);
        Assert.Equal(library.ConfigFile, arguments[Array.IndexOf(arguments, "--ConfigFile") + 1]);
    }

    private static void DeleteWalFiles(ResetLibrary library)
    {
        foreach (var file in new[] { library.DatabaseFile + "-wal", library.DatabaseFile + "-shm" })
        {
            File.Delete(file);
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>Everything the reset must NOT change: every table but the admin's row and the refresh tokens, the files, the config file.</summary>
    private static async Task<string> SnapshotAsync(ResetLibrary library)
    {
        var text = new System.Text.StringBuilder();
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = library.DatabaseFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            await connection.OpenAsync();
            var tables = new List<string>();
            await using (var list = connection.CreateCommand())
            {
                list.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
                await using var reader = await list.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    tables.Add(reader.GetString(0));
                }
            }

            foreach (var table in tables.Where(t => t is not "RefreshTokens"))
            {
                await using var dump = connection.CreateCommand();
                dump.CommandText = table == "AspNetUsers"
                    ? "SELECT * FROM AspNetUsers WHERE Id NOT IN (SELECT ur.UserId FROM AspNetUserRoles ur JOIN AspNetRoles r ON r.Id = ur.RoleId WHERE r.Name = 'Admin') ORDER BY Id;"
                    : $"SELECT * FROM \"{table}\" ORDER BY 1;";
                await using var reader = await dump.ExecuteReaderAsync();
                text.Append(table).Append(':');
                while (await reader.ReadAsync())
                {
                    for (var i = 0; i < reader.FieldCount; i++)
                    {
                        text.Append(reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)).Append('|');
                    }

                    text.AppendLine();
                }
            }
        }

        foreach (var folder in new[] { "library", "thumbs", "data" })
        {
            var root = Path.Combine(library.StorageRoot, folder);
            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories).Where(f => !f.Contains("library.db", StringComparison.Ordinal)).Order())
            {
                text.Append(Path.GetRelativePath(library.StorageRoot, file)).Append(' ').Append(new FileInfo(file).Length).AppendLine();
            }
        }

        text.Append(await File.ReadAllTextAsync(library.ConfigFile));
        text.Append(await File.ReadAllTextAsync(Path.Combine(library.StorageRoot, "photolibrary-library.json")));
        return text.ToString();
    }
}
