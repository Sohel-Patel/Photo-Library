using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Server.Auth;

namespace PhotoLibrary.Server.Tests.Auth;

/// <summary>Task 4.9b: <c>GET server/key</c> and <c>POST server/prove</c>.</summary>
public sealed class ServerProofTests
{
    private const string ProvePath = "/api/v1/server/prove";
    private const string KeyPath = "/api/v1/server/key";

    // ---- The key ----

    [Fact]
    public async Task PublicKey_NeedsAMemberLogin()
    {
        await using var server = new ApiTestServer();
        var member = await server.SetupAndLoginAsync();
        var admin = await server.LoginAdminOkAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await server.GetAsync(KeyPath, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await server.GetAsync(KeyPath, admin.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await server.GetAsync(KeyPath, member.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task PublicKey_StaysTheSameAfterARestart_ButTheStartNumberIsNew()
    {
        using var root = new TempFolder();
        byte[] key, startNumber;
        await using (var first = new ApiTestServer(root.Path))
        {
            key = await ReadKeyAsync(first, (await first.SetupAndLoginAsync()).AccessToken);
            startNumber = first.Factory.Services.GetRequiredService<ServerIdentityKey>().StartNumber;
        }

        await using var second = new ApiTestServer(root.Path);

        Assert.Equal(key, await ReadKeyAsync(second, (await second.LoginOkAsync()).AccessToken));
        Assert.NotEqual(startNumber, second.Factory.Services.GetRequiredService<ServerIdentityKey>().StartNumber);
    }

    [Fact]
    public async Task PrivateKey_IsNeverInAnAnswerOrTheLog()
    {
        await using var server = new ApiTestServer(configureServices: ArrivesAt("192.168.1.5", 5090));
        var member = await server.SetupAndLoginAsync();
        var admin = await server.LoginAdminOkAsync();
        var fileText = await File.ReadAllTextAsync(Path.Combine(server.StorageRoot, "data", "server-identity.key"));
        using var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(Convert.FromBase64String(fileText), out _);
        var secret = key.ExportParameters(includePrivateParameters: true).D!;

        var texts = new List<string>
        {
            await (await server.GetAsync(KeyPath, member.AccessToken)).Content.ReadAsStringAsync(),
            await (await AskAsync(server.Client, NewRandom())).Content.ReadAsStringAsync(),
            await (await server.GetAsync("/api/v1/server/info", null)).Content.ReadAsStringAsync(),
            await (await server.GetAsync("/api/v1/server/status", member.AccessToken)).Content.ReadAsStringAsync(),
            await (await server.GetAsync("/api/v1/admin/library-report", admin.AccessToken)).Content.ReadAsStringAsync(),
            await (await server.GetAsync("/api/v1/admin/overview", admin.AccessToken)).Content.ReadAsStringAsync(),
            await server.ReadLogAsync(),
        };

        Assert.All(texts, text =>
        {
            Assert.NotEmpty(text);
            Assert.DoesNotContain(fileText, text);
            Assert.DoesNotContain(Convert.ToBase64String(secret), text);
            Assert.DoesNotContain(Convert.ToHexString(secret), text, StringComparison.OrdinalIgnoreCase);
        });

        // Base64 in an answer could hide the key inside a longer value: look at the real bytes too.
        var publicKey = await ReadKeyAsync(server, member.AccessToken);
        Assert.Equal(-1, publicKey.AsSpan().IndexOf(secret));
    }

    [Fact]
    public async Task DamagedKeyFile_DoesNotStopTheServer_ButItProvesNothing()
    {
        using var root = new TempFolder();
        var keyFile = Path.Combine(root.Path, "data", "server-identity.key");
        await using (var first = new ApiTestServer(root.Path))
        {
            await first.SetupAsync();
        }

        await File.WriteAllTextAsync(keyFile, "broken");
        await using var server = new ApiTestServer(root.Path, configureServices: ArrivesAt("192.168.1.5", 5090));
        var member = await server.LoginOkAsync(); // everything else works

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await server.GetAsync(KeyPath, member.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await AskAsync(server.Client, NewRandom())).StatusCode);
        Assert.Equal("broken", await File.ReadAllTextAsync(keyFile)); // never replaced by a new key
        Assert.Contains("cannot be used", await server.ReadLogAsync());
    }

    // ---- The proof, on a real port ----

    [Fact]
    public async Task Proof_IsRightForTheAddressThatWasCalled()
    {
        await using var server = await RealServer.StartAsync();

        foreach (var called in new[] { IPAddress.Loopback, IPAddress.IPv6Loopback }) // two real addresses of this computer
        {
            var random = NewRandom();
            var proof = await server.AskOkAsync(called, random);

            Assert.True(server.IsRight(proof, random, server.ServerId, called, server.Port));

            // The same signature is wrong for everything else.
            var otherAddress = called.Equals(IPAddress.Loopback) ? IPAddress.IPv6Loopback : IPAddress.Loopback;
            Assert.False(server.IsRight(proof, random, server.ServerId, otherAddress, server.Port));
            Assert.False(server.IsRight(proof, random, server.ServerId, IPAddress.Parse("192.168.1.66"), server.Port));
            Assert.False(server.IsRight(proof, random, server.ServerId, called, server.Port - 1));
            Assert.False(server.IsRight(proof, random, Guid.NewGuid(), called, server.Port));
            Assert.False(server.IsRight(proof, NewRandom(), server.ServerId, called, server.Port));
            Assert.False(server.IsRight(proof with { StartNumber = new byte[16] }, random, server.ServerId, called, server.Port));
        }
    }

    [Fact]
    public async Task HostHeader_DoesNotChangeTheProof()
    {
        await using var server = await RealServer.StartAsync();
        var random = NewRandom();

        // What a fake at 192.168.1.66:5090 would send when it passes the phone's question on.
        var proof = await server.AskOkAsync(IPAddress.Loopback, random, request =>
        {
            request.Headers.Host = "192.168.1.66:5090";
            request.Headers.Add("X-Forwarded-Host", "192.168.1.66:5090");
            request.Headers.Add("X-Forwarded-For", "192.168.1.66");
            request.Headers.Add("Forwarded", "host=192.168.1.66:5090");
        });

        Assert.True(server.IsRight(proof, random, server.ServerId, IPAddress.Loopback, server.Port));
        Assert.False(server.IsRight(proof, random, server.ServerId, IPAddress.Parse("192.168.1.66"), 5090));
    }

    [Fact]
    public async Task ManyPhonesAtOnce_AllGetARightProof()
    {
        await using var server = await RealServer.StartAsync();

        await Task.WhenAll(Enumerable.Range(0, 15).Select(async _ =>
        {
            var random = NewRandom();
            var proof = await server.AskOkAsync(IPAddress.Loopback, random);
            Assert.True(server.IsRight(proof, random, server.ServerId, IPAddress.Loopback, server.Port));
        }));
    }

    // ---- The question ----

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    [InlineData(33)]
    public async Task RandomNumber_OfTheWrongLength_IsRefused(int length)
    {
        await using var server = new ApiTestServer(configureServices: ArrivesAt("192.168.1.5", 5090));

        Assert.Equal(HttpStatusCode.BadRequest, (await AskAsync(server.Client, new byte[length])).StatusCode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"random\":null}")]
    [InlineData("{\"random\":\"not base64 !\"}")]
    [InlineData("nonsense")]
    public async Task BrokenQuestion_IsRefused(string body)
    {
        await using var server = new ApiTestServer(configureServices: ArrivesAt("192.168.1.5", 5090));

        var answer = await server.Client.PostAsync(ProvePath, new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
    }

    [Fact]
    public async Task TooManyProofs_Get429()
    {
        await using var server = new ApiTestServer(
            extraSettings: new Dictionary<string, string?> { ["Auth:ProofAttemptsPerMinute"] = "3" },
            configureServices: ArrivesAt("192.168.1.5", 5090));
        await server.SetupAsync();

        var answers = new List<HttpResponseMessage>();
        for (var i = 0; i < 5; i++)
        {
            answers.Add(await AskAsync(server.Client, NewRandom()));
        }

        Assert.All(answers.Take(3), a => Assert.Equal(HttpStatusCode.OK, a.StatusCode));
        Assert.All(answers.Skip(3), a => Assert.Equal(HttpStatusCode.TooManyRequests, a.StatusCode));
        Assert.InRange(int.Parse(answers[4].Headers.GetValues("Retry-After").Single()), 1, 60);
        Assert.Equal(HttpStatusCode.OK, (await server.LoginAsync()).StatusCode); // it has its own counter
    }

    [Fact]
    public async Task TheDefaultLimit_IsTwentyProofsAMinute()
    {
        await using var server = new ApiTestServer(configureServices: ArrivesAt("192.168.1.5", 5090));

        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 21; i++)
        {
            codes.Add((await AskAsync(server.Client, NewRandom())).StatusCode);
        }

        Assert.All(codes.Take(20), code => Assert.Equal(HttpStatusCode.OK, code));
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[20]);
    }

    // ---- The bytes that are signed ----

    [Fact]
    public void SignedBytes_AreExactlyThese()
    {
        // Written out by hand: an app that is already on a phone must still understand a newer server.
        var random = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        var startNumber = Enumerable.Repeat((byte)0xAB, 16).ToArray();

        var message = ServerProof.BuildMessage(
            random, Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"), IPAddress.Parse("192.168.1.5"), 5090, startNumber);

        Assert.Equal(
            "00000019" + Convert.ToHexString("PhotoLibrary-server-proof"u8)
            + "00000020" + "000102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F"
            + "00000010" + "00112233445566778899AABBCCDDEEFF"
            + "00000004" + "C0A80105"
            + "00000002" + "13E2"
            + "00000010" + "ABABABABABABABABABABABABABABABAB",
            Convert.ToHexString(message));
    }

    [Fact]
    public void Ipv4AddressWrittenTheIpv6Way_IsTheSameAddress()
    {
        var id = Guid.NewGuid();
        var random = NewRandom();
        var start = new byte[ServerProof.StartNumberBytes];

        Assert.Equal(
            ServerProof.BuildMessage(random, id, IPAddress.Parse("192.168.1.5"), 5090, start),
            ServerProof.BuildMessage(random, id, IPAddress.Parse("::ffff:192.168.1.5"), 5090, start));
    }

    // ---- Helpers ----

    private static byte[] NewRandom() => RandomNumberGenerator.GetBytes(ServerProof.RandomBytes);

    private static Task<HttpResponseMessage> AskAsync(HttpClient client, byte[] random) =>
        client.PostAsJsonAsync(ProvePath, new ServerProofRequest { Random = random });

    private static async Task<byte[]> ReadKeyAsync(ApiTestServer server, string accessToken) =>
        (await (await server.GetAsync(KeyPath, accessToken)).Content.ReadFromJsonAsync<ServerKeyResponse>())!.PublicKey;

    /// <summary>The in-memory server has no real connection, so it has no address of its own. This gives it one.</summary>
    private static Action<IServiceCollection> ArrivesAt(string address, int port) =>
        services => services.AddSingleton<IStartupFilter>(new LocalAddressFilter(IPAddress.Parse(address), port));

    private sealed class LocalAddressFilter(IPAddress address, int port) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                context.Connection.LocalIpAddress = address;
                context.Connection.LocalPort = port;
                return following(context);
            });
            next(app);
        };
    }

    /// <summary>The server on a real TCP port of this computer (127.0.0.1 and ::1), because only a real connection has a real address.</summary>
    private sealed class RealServer : IAsyncDisposable
    {
        private readonly TempFolder _root = new();
        private readonly WebApplicationFactory<Program> _factory;
        private readonly ECDsa _publicKey = ECDsa.Create();

        private RealServer(int port)
        {
            Port = port;
            _factory = TestServerFactory.Create(new Dictionary<string, string?>
            {
                ["StorageRoot"] = _root.Path,
                ["Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["ListenOnNetwork"] = "false",
            });
        }

        public int Port { get; }

        public Guid ServerId { get; private set; }

        public static async Task<RealServer> StartAsync()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            var server = new RealServer(port);
            server._factory.UseKestrel(port);
            server._factory.StartServer();
            server._publicKey.ImportSubjectPublicKeyInfo(
                server._factory.Services.GetRequiredService<ServerIdentityKey>().PublicKey, out _);
            using var client = new HttpClient();
            var info = await client.GetFromJsonAsync<ServerInfoResponse>($"http://127.0.0.1:{port}/api/v1/server/info");
            server.ServerId = info!.ServerId!.Value;
            return server;
        }

        public async Task<ServerProofResponse> AskOkAsync(IPAddress called, byte[] random, Action<HttpRequestMessage>? change = null)
        {
            using var client = new HttpClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://{new IPEndPoint(called, Port)}{ProvePath}")
            {
                Content = JsonContent.Create(new ServerProofRequest { Random = random }),
            };
            change?.Invoke(request);
            using var answer = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            return (await answer.Content.ReadFromJsonAsync<ServerProofResponse>())!;
        }

        /// <summary>What the phone does: build the same bytes from what IT knows, and check the signature with the saved public key.</summary>
        public bool IsRight(ServerProofResponse proof, byte[] random, Guid serverId, IPAddress address, int port) =>
            _publicKey.VerifyData(
                ServerProof.BuildMessage(random, serverId, address, port, proof.StartNumber), proof.Signature, HashAlgorithmName.SHA256);

        public async ValueTask DisposeAsync()
        {
            _publicKey.Dispose();
            await _factory.DisposeAsync();
            SqliteConnection.ClearAllPools();
            _root.Dispose();
        }
    }
}
