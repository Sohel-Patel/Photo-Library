using System.Text;
using PhotoLibrary.Core.Assets;

namespace PhotoLibrary.Core.Tests.Assets;

public class MediaTypeDetectorTests
{
    [Fact]
    public void Jpeg_bytes_are_detected_as_photo()
    {
        var type = MediaTypeDetector.Detect(TestFiles.Jpeg());

        Assert.Equal(new MediaType(AssetType.Photo, "image/jpeg"), type);
    }

    [Fact]
    public void Png_bytes_are_detected_as_photo()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0];

        Assert.Equal(new MediaType(AssetType.Photo, "image/png"), MediaTypeDetector.Detect(png));
    }

    [Theory]
    [InlineData("GIF89a......", "image/gif")]
    [InlineData("RIFF....WEBPVP8 ", "image/webp")]
    [InlineData("....ftypheic....", "image/heic")]
    [InlineData("....ftypmif1....", "image/heif")]
    public void Other_photo_types_are_detected(string header, string mimeType)
    {
        var type = MediaTypeDetector.Detect(Encoding.ASCII.GetBytes(header));

        Assert.Equal(new MediaType(AssetType.Photo, mimeType), type);
    }

    [Fact]
    public void Mp4_bytes_are_detected_as_video()
    {
        var type = MediaTypeDetector.Detect(TestFiles.Mp4(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

        Assert.Equal(new MediaType(AssetType.Video, "video/mp4"), type);
    }

    [Theory]
    [InlineData("....ftypmp42....", "video/mp4")]
    [InlineData("....ftypqt  ....", "video/quicktime")]
    [InlineData("....ftyp3gp4....", "video/3gpp")]
    public void Other_video_types_are_detected(string header, string mimeType)
    {
        var type = MediaTypeDetector.Detect(Encoding.ASCII.GetBytes(header));

        Assert.Equal(new MediaType(AssetType.Video, mimeType), type);
    }

    [Theory]
    [InlineData("Hello, this is a text file")]
    [InlineData("%PDF-1.7 a document")]
    [InlineData("....ftypcrx ....")] // a known box format, but not a photo or video we support
    [InlineData("")]
    public void Unsupported_files_return_null(string content)
    {
        Assert.Null(MediaTypeDetector.Detect(Encoding.ASCII.GetBytes(content)));
    }

    [Fact]
    public async Task Type_comes_from_the_bytes_not_from_the_file_name()
    {
        using var folder = new TempFolder();
        var textCalledJpg = TestFiles.Save(folder, "holiday.jpg", "not really a photo"u8.ToArray());
        var jpegCalledTxt = TestFiles.Save(folder, "notes.txt", TestFiles.Jpeg());

        Assert.Null(await MediaTypeDetector.DetectAsync(textCalledJpg, CancellationToken.None));
        Assert.Equal("image/jpeg", (await MediaTypeDetector.DetectAsync(jpegCalledTxt, CancellationToken.None))?.MimeType);
    }

    [Fact]
    public void Supported_list_has_exactly_the_types_the_detector_can_find()
    {
        // One example header for every type the detector knows.
        string[] headers =
        [
            "GIF89a......", "RIFF....WEBPVP8 ", "....ftypheic....", "....ftypmif1....",
            "....ftypmp42....", "....ftypqt  ....", "....ftyp3gp4....", "....ftyp3g2a....",
        ];
        var found = headers
            .Select(h => MediaTypeDetector.Detect(Encoding.ASCII.GetBytes(h)))
            .Append(MediaTypeDetector.Detect(TestFiles.Jpeg()))
            .Append(MediaTypeDetector.Detect([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0]))
            .ToList();

        Assert.DoesNotContain(null, found);
        Assert.Equal(
            found.Select(t => t!.MimeType).Order(),
            MediaTypeDetector.Supported.Select(t => t.MimeType).Order());
    }

    [Fact]
    public async Task Very_small_file_does_not_crash()
    {
        using var folder = new TempFolder();
        var path = TestFiles.Save(folder, "tiny.bin", [0xFF]);

        Assert.Null(await MediaTypeDetector.DetectAsync(path, CancellationToken.None));
    }
}
