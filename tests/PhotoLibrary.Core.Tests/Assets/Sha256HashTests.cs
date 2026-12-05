using PhotoLibrary.Core.Assets;

namespace PhotoLibrary.Core.Tests.Assets;

public class Sha256HashTests
{
    // The SHA-256 hash of the text "hello".
    private const string Hello = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824";

    [Fact]
    public void Valid_lower_case_hash_is_accepted()
    {
        Assert.True(Sha256Hash.TryNormalize(Hello, out var hash));
        Assert.Equal(Hello, hash);
    }

    [Fact]
    public void Upper_case_hash_is_turned_into_lower_case()
    {
        Assert.True(Sha256Hash.TryNormalize(Hello.ToUpperInvariant(), out var hash));
        Assert.Equal(Hello, hash);
    }

    [Fact]
    public void Spaces_around_the_hash_are_ignored()
    {
        Assert.True(Sha256Hash.TryNormalize($"  {Hello} ", out var hash));
        Assert.Equal(Hello, hash);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData(Hello + "0")]
    public void Hash_with_wrong_length_is_rejected(string value)
    {
        Assert.False(Sha256Hash.TryNormalize(value, out _));
    }

    [Theory]
    [InlineData("zcf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824")] // 'z' is not hex
    [InlineData("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b982-")]
    [InlineData("../24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824")]
    public void Hash_with_non_hex_characters_is_rejected(string value)
    {
        Assert.False(Sha256Hash.TryNormalize(value, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_or_missing_hash_is_rejected(string? value)
    {
        Assert.False(Sha256Hash.TryNormalize(value, out _));
    }

    [Fact]
    public async Task Hash_of_a_file_is_correct()
    {
        using var folder = new TempFolder();
        var path = TestFiles.Save(folder, "hello.txt", "hello"u8.ToArray());

        var hash = await Sha256Hash.ComputeAsync(path, CancellationToken.None);

        Assert.Equal(Hello, hash);
    }

    [Fact]
    public async Task Same_file_gives_same_hash()
    {
        using var folder = new TempFolder();
        var first = TestFiles.Save(folder, "a.jpg", TestFiles.Jpeg("2024:07:15 18:30:00"));
        var copy = TestFiles.Save(folder, "b.jpg", TestFiles.Jpeg("2024:07:15 18:30:00"));

        Assert.Equal(
            await Sha256Hash.ComputeAsync(first, CancellationToken.None),
            await Sha256Hash.ComputeAsync(copy, CancellationToken.None));
    }

    [Fact]
    public async Task Different_files_give_different_hashes()
    {
        using var folder = new TempFolder();
        var first = TestFiles.Save(folder, "a.jpg", TestFiles.Jpeg("2024:07:15 18:30:00"));
        var other = TestFiles.Save(folder, "b.jpg", TestFiles.Jpeg("2024:07:15 18:30:01"));

        Assert.NotEqual(
            await Sha256Hash.ComputeAsync(first, CancellationToken.None),
            await Sha256Hash.ComputeAsync(other, CancellationToken.None));
    }
}
