using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Data;

namespace PhotoLibrary.Server.Tests.Auth;

/// <summary>
/// A test server with its own temp storage root and a fake clock, plus short helpers
/// for the auth endpoints, so each test reads like a list of steps.
/// </summary>
internal sealed class ApiTestServer : IAsyncDisposable
{
    public const string AdminName = "admin";
    public const string AdminPassword = "correct horse battery";

    private readonly bool _deleteStorageRootOnDispose;

    /// <param name="storageRoot">Pass the root of an earlier server to "restart" on the same data.</param>
    public ApiTestServer(string? storageRoot = null, IDictionary<string, string?>? extraSettings = null)
    {
        _deleteStorageRootOnDispose = storageRoot is null;
        StorageRoot = storageRoot ?? Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", Guid.NewGuid().ToString("N"));

        var settings = new Dictionary<string, string?> { ["StorageRoot"] = StorageRoot };
        foreach (var (key, value) in extraSettings ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        Factory = TestServerFactory.Create(settings, services => services.AddSingleton<TimeProvider>(Clock));
        Client = Factory.CreateClient(); // starts the server
    }

    public string StorageRoot { get; }

    /// <summary>The server's clock. Call <c>Clock.Advance(...)</c> to move time forward.</summary>
    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    public WebApplicationFactory<Program> Factory { get; }

    public HttpClient Client { get; }

    public Task<HttpResponseMessage> SetupAsync(string userName = AdminName, string password = AdminPassword) =>
        Client.PostAsJsonAsync("/api/v1/setup", new SetupRequest { UserName = userName, Password = password });

    public Task<HttpResponseMessage> LoginAsync(
        string userName = AdminName, string password = AdminPassword, string deviceName = "Test phone") =>
        Client.PostAsJsonAsync("/api/v1/auth/login",
            new LoginRequest { UserName = userName, Password = password, DeviceName = deviceName });

    /// <summary>Logs in and returns the tokens; fails the test if login does not work.</summary>
    public async Task<TokenResponse> LoginOkAsync(string deviceName = "Test phone")
    {
        var response = await LoginAsync(deviceName: deviceName);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
    }

    /// <summary>Runs setup and logs in as the admin.</summary>
    public async Task<TokenResponse> SetupAndLoginAsync(string deviceName = "Test phone")
    {
        Assert.Equal(HttpStatusCode.Created, (await SetupAsync()).StatusCode);
        return await LoginOkAsync(deviceName);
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
