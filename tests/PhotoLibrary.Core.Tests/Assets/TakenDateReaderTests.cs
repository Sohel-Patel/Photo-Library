using PhotoLibrary.Core.Assets;

namespace PhotoLibrary.Core.Tests.Assets;

public class TakenDateReaderTests
{
    // The tests pretend the server is in India (UTC+05:30), so the results are the same on every PC.
    private static readonly TimeZoneInfo ServerZone =
        TimeZoneInfo.CreateCustomTimeZone("Test India", TimeSpan.FromMinutes(330), "Test India", "Test India");

    private static readonly DateTime UploadedAtUtc = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

    private readonly TakenDateReader _reader = new(ServerZone);

    [Fact]
    public void Photo_with_exif_date_uses_exif_date()
    {
        using var folder = new TempFolder();
        var path = TestFiles.Save(folder, "IMG.jpg", TestFiles.Jpeg("2024:07:15 18:30:00"));

        var date = _reader.Read(path, fileModifiedUtc: null, UploadedAtUtc, CancellationToken.None);

        Assert.Equal(DateSource.Exif, date.Source);
        Assert.Equal(new DateTime(2024, 7, 15, 18, 30, 0), date.Local);
        // No offset in the photo, so the server's time zone (+05:30) is used.
        Assert.Equal(new DateTime(2024, 7, 15, 13, 0, 0, DateTimeKind.Utc), date.Utc);
    }

    [Fact]
    public void Photo_with_exif_offset_gets_correct_utc_time()
    {
        using var folder = new TempFolder();
        // Taken in New York in summer (UTC-04:00), uploaded to a server in India.
        var path = TestFiles.Save(folder, "IMG.jpg", TestFiles.Jpeg("2024:07:15 18:30:00", "-04:00"));

        var date = _reader.Read(path, fileModifiedUtc: null, UploadedAtUtc, CancellationToken.None);

        Assert.Equal(DateSource.Exif, date.Source);
        Assert.Equal(new DateTime(2024, 7, 15, 18, 30, 0), date.Local); // the clock time in New York
        Assert.Equal(new DateTime(2024, 7, 15, 22, 30, 0, DateTimeKind.Utc), date.Utc);
    }

    [Fact]
    public void Photo_without_exif_uses_phone_file_date()
    {
        using var folder = new TempFolder();
        var path = TestFiles.Save(folder, "IMG.jpg", TestFiles.Jpeg());
        var modifiedUtc = new DateTime(2023, 3, 10, 20, 0, 0, DateTimeKind.Utc);

        var date = _reader.Read(path, modifiedUtc, UploadedAtUtc, CancellationToken.None);

        Assert.Equal(DateSource.FileDate, date.Source);
        Assert.Equal(modifiedUtc, date.Utc);
        Assert.Equal(new DateTime(2023, 3, 11, 1, 30, 0), date.Local); // 20:00 UTC is 01:30 next day in India
    }

    [Fact]
    public void No_dates_at_all_uses_upload_time()
    {
        using var folder = new TempFolder();
        var path = TestFiles.Save(folder, "IMG.jpg", TestFiles.Jpeg());

        var date = _reader.Read(path, fileModifiedUtc: null, UploadedAtUtc, CancellationToken.None);

        Assert.Equal(DateSource.UploadTime, date.Source);
        Assert.Equal(UploadedAtUtc, date.Utc);
    }

    [Fact]
    public void Video_uses_created_time_from_movie_header()
    {
        using var folder = new TempFolder();
        var createdUtc = new DateTime(2025, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var path = TestFiles.Save(folder, "VID.mp4", TestFiles.Mp4(createdUtc));

        var date = _reader.Read(path, fileModifiedUtc: null, UploadedAtUtc, CancellationToken.None);

        Assert.Equal(DateSource.Exif, date.Source);
        Assert.Equal(createdUtc, date.Utc);
        Assert.Equal(new DateTime(2025, 1, 1, 15, 30, 0), date.Local);
    }

    [Fact]
    public void Exif_date_in_the_future_is_ignored()
    {
        using var folder = new TempFolder();
        var path = TestFiles.Save(folder, "IMG.jpg", TestFiles.Jpeg("2030:01:01 10:00:00"));
        var modifiedUtc = new DateTime(2023, 3, 10, 20, 0, 0, DateTimeKind.Utc);

        var date = _reader.Read(path, modifiedUtc, UploadedAtUtc, CancellationToken.None);

        Assert.Equal(DateSource.FileDate, date.Source);
    }

    [Fact]
    public void Very_old_exif_date_is_ignored()
    {
        using var folder = new TempFolder();
        // A camera with an empty clock battery often writes a date like this.
        var path = TestFiles.Save(folder, "IMG.jpg", TestFiles.Jpeg("1904:01:01 00:00:00"));

        var date = _reader.Read(path, fileModifiedUtc: null, UploadedAtUtc, CancellationToken.None);

        Assert.Equal(DateSource.UploadTime, date.Source);
    }

    [Fact]
    public void Broken_exif_date_falls_back_to_file_date()
    {
        using var folder = new TempFolder();
        var path = TestFiles.Save(folder, "IMG.jpg", TestFiles.Jpeg("0000:00:00 00:00:00"));
        var modifiedUtc = new DateTime(2023, 3, 10, 20, 0, 0, DateTimeKind.Utc);

        var date = _reader.Read(path, modifiedUtc, UploadedAtUtc, CancellationToken.None);

        Assert.Equal(DateSource.FileDate, date.Source);
    }

    [Fact]
    public void File_that_is_not_a_photo_does_not_crash()
    {
        using var folder = new TempFolder();
        var path = TestFiles.Save(folder, "junk.jpg", "random bytes, not a photo"u8.ToArray());

        var date = _reader.Read(path, fileModifiedUtc: null, UploadedAtUtc, CancellationToken.None);

        Assert.Equal(DateSource.UploadTime, date.Source);
    }

    [Fact]
    public void Reading_the_date_does_not_change_the_file()
    {
        using var folder = new TempFolder();
        var bytes = TestFiles.Jpeg("2024:07:15 18:30:00", "+05:30");
        var path = TestFiles.Save(folder, "IMG.jpg", bytes);

        _reader.Read(path, fileModifiedUtc: null, UploadedAtUtc, CancellationToken.None);

        Assert.Equal(bytes, File.ReadAllBytes(path));
    }
}
