using PhotoLibrary.Core.Auth;

namespace PhotoLibrary.Core.Tests.Auth;

public class RecoveryCodeTests
{
    [Fact]
    public void RecoveryCode_HasTwentyCharactersInFiveGroups()
    {
        var code = RecoveryCode.Create();

        var groups = code.Split('-');
        Assert.Equal(5, groups.Length);
        Assert.All(groups, g => Assert.Equal(4, g.Length));
        Assert.All(code.Replace("-", ""), c => Assert.Contains(c, RecoveryCode.Alphabet));
    }

    [Fact]
    public void RecoveryCode_HasNoLookAlikeLetters()
    {
        Assert.DoesNotContain('I', RecoveryCode.Alphabet);
        Assert.DoesNotContain('L', RecoveryCode.Alphabet);
        Assert.DoesNotContain('O', RecoveryCode.Alphabet);
        Assert.DoesNotContain('U', RecoveryCode.Alphabet);
        Assert.Equal(32, RecoveryCode.Alphabet.Distinct().Count());
    }

    [Fact]
    public void TwoNewCodes_AreDifferent()
    {
        Assert.NotEqual(RecoveryCode.Create(), RecoveryCode.Create());
    }

    [Fact]
    public void RecoveryCode_TypedInLowercaseWithSpaces_StillMatches()
    {
        var code = RecoveryCode.Create();
        var hash = RecoveryCode.Hash(code);

        var typed = " " + code.ToLowerInvariant().Replace("-", " ") + " ";

        Assert.True(RecoveryCode.Matches(typed, hash));
    }

    [Fact]
    public void RecoveryCode_LookAlikeLetters_AreReadAsDigits()
    {
        Assert.Equal("01110000000000000000", RecoveryCode.Normalise("OIL1-0000-0000-0000-0000"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1234-1234-1234-1234-123")] // one character short
    [InlineData("1234-1234-1234-1234-12345")] // one character too many
    [InlineData("1234-1234-1234-1234-123U")] // U is not in the alphabet
    [InlineData("1234-1234-1234-1234-123!")]
    public void NotACode_IsNotNormalised(string typed)
    {
        Assert.Null(RecoveryCode.Normalise(typed));
        Assert.Null(RecoveryCode.Hash(typed));
    }

    [Fact]
    public void WrongCode_DoesNotMatch()
    {
        var hash = RecoveryCode.Hash(RecoveryCode.Create());

        Assert.False(RecoveryCode.Matches(RecoveryCode.Create(), hash));
        Assert.False(RecoveryCode.Matches(null, hash));
        Assert.False(RecoveryCode.Matches(RecoveryCode.Create(), null));
    }

    [Fact]
    public void Hash_IsSixtyFourHexCharacters_AndNotTheCode()
    {
        var code = RecoveryCode.Create();
        var hash = RecoveryCode.Hash(code)!;

        Assert.Equal(64, hash.Length);
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.DoesNotContain(code.Replace("-", ""), hash, StringComparison.OrdinalIgnoreCase);
    }
}
