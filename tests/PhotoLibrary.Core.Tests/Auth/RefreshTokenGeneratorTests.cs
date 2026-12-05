using PhotoLibrary.Core.Auth;

namespace PhotoLibrary.Core.Tests.Auth;

public class RefreshTokenGeneratorTests
{
    [Fact]
    public void Two_new_tokens_are_never_the_same()
    {
        var tokens = Enumerable.Range(0, 1000).Select(_ => RefreshTokenGenerator.Create()).ToHashSet();

        Assert.Equal(1000, tokens.Count);
    }

    [Fact]
    public void Token_is_long_and_safe_to_put_in_a_URL()
    {
        var token = RefreshTokenGenerator.Create();

        Assert.Equal(43, token.Length); // 32 random bytes
        Assert.Matches("^[A-Za-z0-9_-]+$", token);
    }

    [Fact]
    public void Same_token_always_gives_the_same_hash()
    {
        var token = RefreshTokenGenerator.Create();

        Assert.Equal(RefreshTokenGenerator.Hash(token), RefreshTokenGenerator.Hash(token));
    }

    [Fact]
    public void Different_tokens_give_different_hashes()
    {
        Assert.NotEqual(
            RefreshTokenGenerator.Hash(RefreshTokenGenerator.Create()),
            RefreshTokenGenerator.Hash(RefreshTokenGenerator.Create()));
    }

    [Fact]
    public void Hash_is_SHA256_as_lowercase_hex()
    {
        // Known value: SHA-256 of "abc".
        Assert.Equal(
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            RefreshTokenGenerator.Hash("abc"));
    }
}
