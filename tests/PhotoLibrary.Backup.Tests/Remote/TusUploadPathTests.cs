using PhotoLibrary.Backup.Remote;

namespace PhotoLibrary.Backup.Tests.Remote;

/// <summary>The one rule for the address of an upload: only a plain path on the server we already talk to.</summary>
public sealed class TusUploadPathTests
{
    private const string GoodId = "0123456789abcdef0123456789abcdef-fedcba9876543210fedcba9876543210";

    [Fact]
    public void PlainUploadPath_IsAccepted()
    {
        Assert.True(TusUploadPath.TryAccept("/api/v1/uploads/" + GoodId, out var path));
        Assert.Equal("/api/v1/uploads/" + GoodId, path);
    }

    [Theory]
    [InlineData("http://evil.example/api/v1/uploads/abc")]
    [InlineData("https://192.168.1.20:5080/api/v1/uploads/abc")]
    [InlineData("//evil.example/api/v1/uploads/abc")]
    [InlineData("///api/v1/uploads/abc")]
    [InlineData("api/v1/uploads/abc")]
    [InlineData("/api/v1/uploads")]
    [InlineData("/api/v1/uploads/")]
    [InlineData("/api/v1/uploads/abc/def")]
    [InlineData("/api/v1/uploads/../files/abc")]
    [InlineData("/api/v1/uploads/..")]
    [InlineData("/api/v1/uploads/abc?x=1")]
    [InlineData("/api/v1/uploads/abc#top")]
    [InlineData("/api/v1/uploads/ab%2fc")]
    [InlineData("/api/v1/uploads/ab\\c")]
    [InlineData("/api/v1/uploads/ab c")]
    [InlineData("/api/v1/files/abc")]
    [InlineData("/API/V1/UPLOADS/abc")]
    [InlineData("")]
    [InlineData(null)]
    public void AnythingElse_IsRefused(string? location)
    {
        Assert.False(TusUploadPath.TryAccept(location, out var path));
        Assert.Null(path);
    }

    [Fact]
    public void VeryLongId_IsRefused()
    {
        Assert.False(TusUploadPath.TryAccept("/api/v1/uploads/" + new string('a', 129), out _));
    }
}
