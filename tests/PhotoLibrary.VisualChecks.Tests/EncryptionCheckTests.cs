using System.Text;
using PhotoLibrary.VisualChecks.Checks;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The pure parts of check 5.4: reading the recording of the plain port, and judging it.</summary>
public class EncryptionCheckTests
{
    private static PlainRequest? Read(string text) => LinkProxy.ReadRequest(Encoding.ASCII.GetBytes(text), DateTime.UtcNow);

    [Fact]
    public void TheBareQuestion_IsReadWithoutALogin()
    {
        var request = Read("GET /api/v1/server/info HTTP/1.1\r\nHost: 10.0.2.2:5000\r\n\r\n");

        Assert.Equal("GET /api/v1/server/info HTTP/1.1", request!.Line);
        Assert.False(request.HasLogin);
        Assert.Empty(PhoneBackupAccessCheck.ForbiddenPlainRequests([request]));
    }

    [Theory]
    [InlineData("GET /api/v1/auth/me HTTP/1.1\r\nHost: x\r\nAuthorization: Bearer abc\r\n\r\n")]
    [InlineData("GET /api/v1/server/info HTTP/1.1\r\nauthorization: Bearer abc\r\n\r\n")]
    [InlineData("GET /api/v1/files/1/thumb?sig=abc HTTP/1.1\r\nHost: x\r\n\r\n")]
    [InlineData("POST /api/v1/auth/login HTTP/1.1\r\nHost: x\r\n\r\n{}")]
    public void AnythingPrivateOnThePlainPort_IsForbidden(string text)
    {
        Assert.Single(PhoneBackupAccessCheck.ForbiddenPlainRequests([Read(text)!]));
    }

    [Fact]
    public void ASignedLink_IsNotWrittenDown()
    {
        Assert.DoesNotContain("secret", Read("GET /api/v1/files/1/thumb?sig=secret HTTP/1.1\r\n\r\n")!.Line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("the middle of a photo")]
    [InlineData("\u0016\u0003\u0001 an encrypted hello\r\n")]
    public void APieceOfABody_IsNoRequest(string text) => Assert.Null(Read(text));

    [Fact]
    public void BothOldReleases_AreChecked() => Assert.Equal(["0.4.1", "0.5.0"], PhoneBackupAccessCheck.OldReleases.Select(release => release.Version));
}
