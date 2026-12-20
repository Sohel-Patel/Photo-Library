using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Thumbnails;

namespace PhotoLibrary.Server.Tests.Auth;

/// <summary>
/// A test server with its own temp storage root and a fake clock, plus short helpers
/// for the auth endpoints, so each test reads like a list of steps.
/// </summary>
internal sealed class ApiTestServer : IAsyncDisposable
{
    public const string AdminName = "admin";
    public const string AdminPassword = "correct horse battery";

    /// <summary>
    /// The family member who owns the photos in most tests (task 4.6d: the admin has no library). Made on first use by
    /// <see cref="EnsureMemberAsync"/>; <see cref="LoginOkAsync"/> and <see cref="SetupAndLoginAsync"/> log in as this member.
    /// </summary>
    public const string MemberName = "member";

    public const string MemberPassword = "member long password";

    private readonly bool _deleteStorageRootOnDispose;

    /// <param name="storageRoot">Pass the root of an earlier server to "restart" on the same data.</param>
    /// <param name="extraSettings">Config values to add or change, e.g. MaxUploadSizeMb.</param>
    /// <param name="configureServices">Replaces services, e.g. a fake disk that is almost full.</param>
    /// <param name="thumbnailJob">
    /// Run the thumbnail job in the background? Off by default: most tests check a photo right after
    /// the upload (still Pending), and a job running at the same time would make them fail at random.
    /// </param>
    public ApiTestServer(
        string? storageRoot = null,
        IDictionary<string, string?>? extraSettings = null,
        Action<IServiceCollection>? configureServices = null,
        bool thumbnailJob = false)
    {
        _deleteStorageRootOnDispose = storageRoot is null;
        StorageRoot = storageRoot ?? Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", Guid.NewGuid().ToString("N"));

        var settings = new Dictionary<string, string?> { ["StorageRoot"] = StorageRoot };
        foreach (var (key, value) in extraSettings ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        Factory = TestServerFactory.Create(settings, services =>
        {
            services.AddSingleton<TimeProvider>(Clock);
            if (!thumbnailJob)
            {
                services.Remove(services.Single(s => s.ImplementationType == typeof(ThumbnailHostedService)));
            }
            configureServices?.Invoke(services);
        });
        Client = Factory.CreateClient(); // starts the server
    }

    public string StorageRoot { get; }

    /// <summary>The server's clock. Call <c>Clock.Advance(...)</c> to move time forward.</summary>
    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    public WebApplicationFactory<Program> Factory { get; }

    public HttpClient Client { get; }

    /// <param name="serverName">The wizard's server name. Null: not sent (the server uses the computer's name).</param>
    /// <param name="maxStorageGb">The wizard's storage limit in GB. Null: not sent (no limit).</param>
    public Task<HttpResponseMessage> SetupAsync(
        string userName = AdminName,
        string password = AdminPassword,
        string? serverName = null,
        int? maxStorageGb = null) =>
        Client.PostAsJsonAsync("/api/v1/setup", new SetupRequest
        {
            UserName = userName,
            Password = password,
            ServerName = serverName,
            MaxStorageGb = maxStorageGb,
        });

    public Task<HttpResponseMessage> LoginAsync(
        string userName = AdminName, string password = AdminPassword, string deviceName = "Test phone") =>
        Client.PostAsJsonAsync("/api/v1/auth/login",
            new LoginRequest { UserName = userName, Password = password, DeviceName = deviceName });

    /// <summary>Logs in as the MEMBER (made on first use) and returns the tokens; fails the test if login does not work.</summary>
    public async Task<TokenResponse> LoginOkAsync(string deviceName = "Test phone")
    {
        await EnsureMemberAsync();
        var response = await LoginAsync(MemberName, MemberPassword, deviceName);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
    }

    /// <summary>Logs in as the ADMIN (the account the setup made) and returns the tokens.</summary>
    public async Task<TokenResponse> LoginAdminOkAsync(string deviceName = "Test phone")
    {
        var response = await LoginAsync(AdminName, AdminPassword, deviceName);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
    }

    /// <summary>Runs setup and logs in as the member (the admin has no library).</summary>
    public async Task<TokenResponse> SetupAndLoginAsync(string deviceName = "Test phone")
    {
        Assert.Equal(HttpStatusCode.Created, (await SetupAsync()).StatusCode);
        return await LoginOkAsync(deviceName);
    }

    /// <summary>Runs setup and logs in as the admin.</summary>
    public async Task<TokenResponse> SetupAndLoginAdminAsync(string deviceName = "Test phone")
    {
        Assert.Equal(HttpStatusCode.Created, (await SetupAsync()).StatusCode);
        return await LoginAdminOkAsync(deviceName);
    }

    /// <summary>Makes the test member (role User) if it does not exist yet. Setup must be done (the roles exist).</summary>
    public async Task<Guid> EnsureMemberAsync() =>
        await WithDatabaseAsync(async (db, services) =>
        {
            var users = services.GetRequiredService<UserManager<AppUser>>();
            if (await users.FindByNameAsync(MemberName) is { } existing)
            {
                return existing.Id;
            }

            return await CreateMemberCoreAsync(users, MemberName, MemberPassword);
        });

    private static async Task<Guid> CreateMemberCoreAsync(UserManager<AppUser> users, string userName, string password)
    {
        var user = new AppUser { Id = Guid.NewGuid(), UserName = userName, CreatedAtUtc = DateTime.UtcNow };
        Assert.True((await users.CreateAsync(user, password)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, PhotoLibrary.Contracts.Auth.Roles.User)).Succeeded);
        return user.Id;
    }

    public Task<HttpResponseMessage> RefreshAsync(string refreshToken) =>
        Client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest { RefreshToken = refreshToken });

    public Task<HttpResponseMessage> GetMeAsync(string? accessToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }
        return Client.SendAsync(request);
    }

    public Task<HttpResponseMessage> CheckAssetsAsync(string? accessToken, params string[] hashes)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/assets/check")
        {
            Content = JsonContent.Create(new AssetCheckRequest { Hashes = [.. hashes] }),
        };
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }
        return Client.SendAsync(request);
    }

    /// <summary>Runs some code with the server's database, e.g. to check what was saved.</summary>
    public async Task<T> WithDatabaseAsync<T>(Func<PhotoLibraryDbContext, IServiceProvider, Task<T>> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>(), scope.ServiceProvider);
    }

    public async Task<Guid> GetUserIdAsync(string userName)
    {
        if (userName == MemberName)
        {
            return await EnsureMemberAsync(); // the test member is made when first needed
        }

        return await WithDatabaseAsync(async (_, services) =>
            (await services.GetRequiredService<UserManager<AppUser>>().FindByNameAsync(userName))!.Id);
    }

    /// <summary>Creates a normal user (a member, role User) straight in the database. Log in with <see cref="LoginAsync"/>.</summary>
    public Task<Guid> CreateUserAsync(string userName, string password = "another long password") =>
        WithDatabaseAsync(async (_, services) =>
        {
            var user = new AppUser { Id = Guid.NewGuid(), UserName = userName };
            var result = await services.GetRequiredService<UserManager<AppUser>>().CreateAsync(user, password);
            Assert.True(result.Succeeded);
            return user.Id;
        });

    /// <summary>Sets a user's storage limit in bytes (null = no limit).</summary>
    public Task SetQuotaAsync(Guid userId, long? quotaBytes) =>
        WithDatabaseAsync(async (db, _) =>
        {
            var user = await db.Users.SingleAsync(u => u.Id == userId);
            user.QuotaBytes = quotaBytes;
            return await db.SaveChangesAsync();
        });

    /// <summary>Puts a photo row straight into the database, as if it had been uploaded. Returns its id.</summary>
    /// <param name="takenAtLocal">When it was taken, local clock time. Default: now.</param>
    /// <param name="takenAtUtc">When it was taken, in UTC. Default: the same as <paramref name="takenAtLocal"/>.</param>
    public Task<Guid> AddAssetAsync(
        Guid ownerId,
        string sha256,
        bool inTrash = false,
        long sizeBytes = 1234,
        DateTime? takenAtLocal = null,
        DateTime? takenAtUtc = null,
        AssetType type = AssetType.Photo) =>
        WithDatabaseAsync(async (db, _) =>
        {
            var now = DateTime.UtcNow;
            var asset = new Asset
            {
                Id = Guid.NewGuid(),
                OwnerId = ownerId,
                Sha256 = sha256,
                OriginalFileName = type == AssetType.Photo ? "IMG_0001.jpg" : "VID_0001.mp4",
                RelativePath = $"library/test/2026/12/{sha256}.{(type == AssetType.Photo ? "jpg" : "mp4")}",
                Type = type,
                MimeType = type == AssetType.Photo ? "image/jpeg" : "video/mp4",
                SizeBytes = sizeBytes,
                TakenAtUtc = takenAtUtc ?? takenAtLocal ?? now,
                TakenAtLocal = takenAtLocal ?? now,
                TakenAtSource = DateSource.UploadTime,
                ThumbStatus = ThumbStatus.Pending,
                UploadedAtUtc = now,
                DeletedAtUtc = inTrash ? now : null,
            };
            db.Assets.Add(asset);
            await db.SaveChangesAsync();
            return asset.Id;
        });

    /// <summary>Sends a GET request, with the access token if there is one.</summary>
    public Task<HttpResponseMessage> GetAsync(string path, string? accessToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }
        return Client.SendAsync(request);
    }

    /// <summary>
    /// Reads the server's log file as it is now. Serilog writes each line at once, and FileShare.ReadWrite
    /// lets us read while the server still has the file open.
    /// </summary>
    public async Task<string> ReadLogAsync()
    {
        var logFile = Assert.Single(Directory.GetFiles(Path.Combine(StorageRoot, "logs"), "photolibrary-*.log"));
        await using var stream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Factory.DisposeAsync();

        // SQLite keeps closed connections in a pool, which keeps the file open.
        // Close them, or Windows will not let us delete the test folder.
        SqliteConnection.ClearAllPools();
        if (_deleteStorageRootOnDispose && Directory.Exists(StorageRoot))
        {
            Directory.Delete(StorageRoot, recursive: true);
        }
    }
}
