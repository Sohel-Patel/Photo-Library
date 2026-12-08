using PhotoLibrary.Core.Auth;

namespace PhotoLibrary.Core.Tests.Auth;

/// <summary>The one-time codes of the pairing QR code (task 3.5a).</summary>
public class PairingCodeGeneratorTests
{
    [Fact]
    public void ACode_Is22Characters_AndSafeInALink()
    {
        var code = PairingCodeGenerator.Create();

        Assert.Equal(22, code.Length);
        Assert.All(code, c => Assert.True(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));
    }

    [Fact]
    public void TwoCodes_AreNeverTheSame()
    {
        var codes = Enumerable.Range(0, 200).Select(_ => PairingCodeGenerator.Create()).ToList();

        Assert.Equal(codes.Count, codes.Distinct().Count());
    }

    [Fact]
    public void TheHash_Is64HexCharacters_AndIsNotTheCode()
    {
        var code = PairingCodeGenerator.Create();

        var hash = PairingCodeGenerator.Hash(code);

        Assert.Equal(64, hash.Length);
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.DoesNotContain(code, hash);
        Assert.Equal(hash, PairingCodeGenerator.Hash(code)); // the same code always gives the same hash
    }

    [Fact]
    public void ANewCode_LooksValid()
    {
        Assert.True(PairingCodeGenerator.LooksValid(PairingCodeGenerator.Create()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("tooshort")]
    [InlineData("1234567890123456789012345")] // too long
    [InlineData("12345678901234567890 2")] // a space
    [InlineData("1234567890123456789.12")] // a dot
    [InlineData("12345678901234567890/2")] // a slash
    public void WrongShapes_DoNotLookValid(string? text)
    {
        Assert.False(PairingCodeGenerator.LooksValid(text));
    }
}
