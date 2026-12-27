using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.VisualChecks.Checks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The rules of check 4.9 Part C (the emulator): the fake server, the app's log lines, the saved settings. No phone.</summary>
public sealed class FindServerEmulatorTests
{
    [Theory]
    [InlineData(null, null, "A")]
    [InlineData(null, "DM9PU8JRDEEIBQOF", "B")]
    [InlineData(null, "emulator-5554", "C")]
    [InlineData("a, b, c", null, "A,B,C")]
    public void Parts_FitTheDevice(string? variable, string? device, string expected) =>
        Assert.Equal(expected, string.Join(",", FindServerCheck.ChooseParts(variable, device)));

    [Fact]
    public void Parts_ThatDoNotExist_AreAnError() => Assert.Throws<VisualCheckException>(() => FindServerCheck.ChooseParts("D", null));

    [Fact]
    public void SearchLines_AreFoundInTheAppsLog()
    {
        const string log = "--------- beginning of main\r\nI/PhotoLibrary( 4711): Server search: not found, 2 refused (2 broken)\r\nI/PhotoLibrary( 4711): something else\r\n";

        Assert.Equal(["Server search: not found, 2 refused (2 broken)"], FindServerCheck.SearchLines(log));
    }

    [Theory]
    [InlineData("Server search: not found, 21 refused (20 wrong network, 1 no proof)", true)]
    [InlineData("Server search: found at 192.168.1.20", false)]
    [InlineData("Server search: refused 0123456789abcdef", false)]
    [InlineData("Server search: refused Smith", false)]
    public void SearchLine_WithAnAddressAnIdOrAName_IsNotClean(string line, bool clean) => Assert.Equal(clean, FindServerCheck.IsCleanSearchLine(line));

    [Fact]
    public void SavedText_IsReadFromAndroidsFile()
    {
        const string xml = "<map>\n<string name=\"server.key\">AB+/=&amp;</string>\n<string name=\"server.name\"></string></map>";

        Assert.Equal("AB+/=&", FindServerCheck.SavedText(xml, "server.key"));
        Assert.Equal("", FindServerCheck.SavedText(xml, "server.name"));
        Assert.Null(FindServerCheck.SavedText(xml, "server.address"));
    }

    [Fact]
    public async Task FakeServer_SignsWithItsOwnKey_AndWritesTheQuestionDown()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var id = Guid.NewGuid();
        await using var fake = new PretendFoundServer(IPAddress.Loopback, id, key);
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{fake.Port}/") };
        var random = RandomNumberGenerator.GetBytes(32);

        var answer = await (await http.PostAsJsonAsync("api/v1/server/prove", new ServerProofRequest { Random = random })).Content.ReadFromJsonAsync<ServerProofResponse>();

        var message = ServerProof.BuildMessage(random, id, IPAddress.Loopback, fake.Port, answer!.StartNumber);
        Assert.True(key.VerifyData(message, answer.Signature, HashAlgorithmName.SHA256));
        Assert.Null(Assert.Single(fake.Requests).Problem());
    }

    [Fact]
    public async Task FakeServer_ReportsALogin_OrAnyOtherRequest()
    {
        await using var fake = new PretendFoundServer(IPAddress.Loopback, Guid.NewGuid());
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{fake.Port}/") };

        await http.GetAsync("api/v1/server/info");
        http.DefaultRequestHeaders.Authorization = new("Bearer", "secret-token");
        await http.PostAsJsonAsync("api/v1/server/prove", new ServerProofRequest { Random = new byte[32] });

        Assert.Contains("another request", fake.Requests[0].Problem());
        Assert.Equal("a header that does not belong there: Authorization", fake.Requests[1].Problem()); // the name only, not the value
    }
}
