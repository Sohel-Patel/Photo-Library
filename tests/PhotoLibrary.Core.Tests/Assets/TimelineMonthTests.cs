using PhotoLibrary.Core.Assets;

namespace PhotoLibrary.Core.Tests.Assets;

public sealed class TimelineMonthTests
{
    [Fact]
    public void Good_month_is_read()
    {
        Assert.True(TimelineMonth.TryParse("2026-03", out var month));

        Assert.Equal(2026, month.Year);
        Assert.Equal(3, month.Month);
    }

    [Fact]
    public void Month_starts_on_the_first_and_ends_on_the_first_of_the_next_month()
    {
        Assert.True(TimelineMonth.TryParse("2026-03", out var month));

        Assert.Equal(new DateTime(2026, 3, 1), month.Start);
        Assert.Equal(new DateTime(2026, 4, 1), month.End);
    }

    [Fact]
    public void December_ends_on_1_January()
    {
        Assert.True(TimelineMonth.TryParse("2026-12", out var month));

        Assert.Equal(new DateTime(2027, 1, 1), month.End);
    }

    [Theory]
    [InlineData("2026-00")]
    [InlineData("2026-13")]
    public void Month_outside_1_to_12_is_refused(string text)
    {
        Assert.False(TimelineMonth.TryParse(text, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2026-1")]    // month needs 2 digits
    [InlineData("26-12")]     // year needs 4 digits
    [InlineData("2026/12")]
    [InlineData("2026-12-05")]
    [InlineData("december")]
    [InlineData("+026-12")]
    [InlineData("9999-12")]   // its end (year 10000) does not fit in a DateTime
    public void Wrong_format_is_refused(string? text)
    {
        Assert.False(TimelineMonth.TryParse(text, out _));
    }

    [Fact]
    public void Month_is_written_as_year_dash_two_digit_month()
    {
        Assert.Equal("2026-03", new TimelineMonth(2026, 3).ToString());
    }
}
