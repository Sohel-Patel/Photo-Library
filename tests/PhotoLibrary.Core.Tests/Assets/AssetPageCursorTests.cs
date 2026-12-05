using PhotoLibrary.Core.Assets;

namespace PhotoLibrary.Core.Tests.Assets;

public sealed class AssetPageCursorTests
{
    [Fact]
    public void Cursor_survives_a_round_trip()
    {
        // 1234567 ticks = less than a second: the exact time must come back, not a rounded one.
        var original = new AssetPageCursor(new DateTime(2026, 12, 5, 10, 30, 0, DateTimeKind.Utc).AddTicks(1234567), Guid.NewGuid());

        Assert.True(AssetPageCursor.TryParse(original.ToText(), out var parsed));

        Assert.Equal(original, parsed);
    }

    [Fact]
    public void Cursor_text_is_safe_in_a_url()
    {
        var text = new AssetPageCursor(DateTime.UtcNow, Guid.NewGuid()).ToText();

        Assert.Equal(Uri.EscapeDataString(text), text); // nothing had to be escaped
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("123")]                                       // no id
    [InlineData("abc_3f2a8b5c1d4e4f6a9b7c8d9e0f1a2b3c")]      // time is not a number
    [InlineData("-5_3f2a8b5c1d4e4f6a9b7c8d9e0f1a2b3c")]       // negative time
    [InlineData("99999999999999999999_3f2a8b5c1d4e4f6a9b7c8d9e0f1a2b3c")] // time too big
    [InlineData("638000000000000000_not-a-guid")]
    [InlineData("638000000000000000_3f2a8b5c1d4e4f6a9b7c8d9e0f1a2b3c_extra")]
    public void Broken_cursor_is_refused(string? text)
    {
        Assert.False(AssetPageCursor.TryParse(text, out _));
    }
}
