using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The small link changes the checks use to test that the server refuses changed links.</summary>
public sealed class LinkTricksTests
{
    private const string SmallLink = "http://localhost:5080/api/v1/files/abc/small?u=1&v=2&exp=3&sig=Xyz-_123";

    [Fact]
    public void ChangedSignature_DiffersInExactlyOneLetter()
    {
        var changed = LinkTricks.ChangeOneSignatureLetter(SmallLink);

        Assert.Equal(SmallLink.Length, changed.Length);
        Assert.Equal(1, SmallLink.Zip(changed).Count(pair => pair.First != pair.Second));
        Assert.StartsWith(SmallLink[..SmallLink.IndexOf("sig=", StringComparison.Ordinal)], changed);
    }

    [Fact]
    public void SignatureStartingWithA_IsStillChanged()
    {
        var changed = LinkTricks.ChangeOneSignatureLetter("http://x/files/abc/small?sig=AAAA");

        Assert.Equal("http://x/files/abc/small?sig=BAAA", changed);
    }

    [Fact]
    public void LinkWithoutSignature_IsRefused()
    {
        Assert.Throws<ArgumentException>(() => LinkTricks.ChangeOneSignatureLetter("http://x/files/abc/small?u=1"));
    }

    [Fact]
    public void ChangedKind_KeepsEverythingElse()
    {
        var changed = LinkTricks.ChangeKind(SmallLink, "small", "original");

        Assert.Equal("http://localhost:5080/api/v1/files/abc/original?u=1&v=2&exp=3&sig=Xyz-_123", changed);
    }

    [Fact]
    public void ChangedKind_RefusesALinkOfAnotherKind()
    {
        Assert.Throws<ArgumentException>(() => LinkTricks.ChangeKind(SmallLink, "preview", "original"));
    }
}
