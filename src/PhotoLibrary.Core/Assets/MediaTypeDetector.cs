using System.Text;

namespace PhotoLibrary.Core.Assets;

/// <summary>
/// Finds the file type from the first bytes of the file (its "magic number"), never from the
/// file name. A client could call any file "photo.jpg", but it cannot fake the bytes and still
/// be a photo.
/// </summary>
/// <remarks>
/// Supported: JPEG, PNG, GIF, WebP, HEIC/HEIF photos and MP4, MOV, 3GP videos.
/// Anything else returns null, and the server refuses it.
/// </remarks>
public static class MediaTypeDetector
{
    /// <summary>How many bytes from the start of the file we need to look at.</summary>
    public const int HeaderLength = 16;

    private static readonly MediaType Jpeg = new(AssetType.Photo, "image/jpeg");
    private static readonly MediaType Png = new(AssetType.Photo, "image/png");
    private static readonly MediaType Gif = new(AssetType.Photo, "image/gif");
    private static readonly MediaType WebP = new(AssetType.Photo, "image/webp");
    private static readonly MediaType Heic = new(AssetType.Photo, "image/heic");
    private static readonly MediaType Heif = new(AssetType.Photo, "image/heif");
    private static readonly MediaType Mp4 = new(AssetType.Video, "video/mp4");
    private static readonly MediaType QuickTime = new(AssetType.Video, "video/quicktime");
    private static readonly MediaType ThreeGp = new(AssetType.Video, "video/3gpp");
    private static readonly MediaType ThreeGp2 = new(AssetType.Video, "video/3gpp2");

    /// <summary>
    /// Every type the server accepts: the one place for the list (the status endpoint tells the apps from it).
    /// Keep it after the fields above, or it would be filled with nulls.
    /// </summary>
    public static IReadOnlyList<MediaType> Supported { get; } =
        [Jpeg, Png, Gif, WebP, Heic, Heif, Mp4, QuickTime, ThreeGp, ThreeGp2];

    /// <summary>Every JPEG starts with these 3 bytes.</summary>
    private static ReadOnlySpan<byte> JpegStart => [0xFF, 0xD8, 0xFF];

    /// <summary>Every PNG starts with these 8 bytes.</summary>
    private static ReadOnlySpan<byte> PngStart => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Reads the first bytes of the file and finds its type. Null if the type is not supported.</summary>
    public static async Task<MediaType?> DetectAsync(string filePath, CancellationToken cancellationToken)
    {
        var header = new byte[HeaderLength];

        await using var stream = new FileStream(
            filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: HeaderLength, FileOptions.Asynchronous);

        var read = await stream.ReadAtLeastAsync(header, HeaderLength, throwOnEndOfStream: false, cancellationToken);
        return Detect(header.AsSpan(0, read));
    }

    /// <summary>Finds the type from the first bytes of a file. Null if the type is not supported.</summary>
    public static MediaType? Detect(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith(JpegStart))
        {
            return Jpeg;
        }

        if (header.StartsWith(PngStart))
        {
            return Png;
        }

        if (header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8))
        {
            return Gif;
        }

        // WebP: "RIFF", 4 bytes of size, then "WEBP".
        if (header.Length >= 12 && header.StartsWith("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8))
        {
            return WebP;
        }

        // HEIC, MP4, MOV and 3GP all start with a box: 4 bytes of size, "ftyp", then a 4-letter "brand".
        if (header.Length >= 12 && header[4..8].SequenceEqual("ftyp"u8))
        {
            return FromBrand(Encoding.ASCII.GetString(header[8..12]));
        }

        return null;
    }

    /// <summary>The brand says which kind of "ftyp" file this is.</summary>
    private static MediaType? FromBrand(string brand) => brand switch
    {
        "heic" or "heix" => Heic,
        "mif1" => Heif,
        "qt  " => QuickTime,
        "isom" or "iso2" or "iso4" or "iso5" or "iso6" or "mp41" or "mp42" or "avc1" or "M4V " or "mmp4" => Mp4,
        _ when brand.StartsWith("3gp", StringComparison.Ordinal) || brand.StartsWith("3gg", StringComparison.Ordinal) => ThreeGp,
        _ when brand.StartsWith("3g2", StringComparison.Ordinal) => ThreeGp2,
        _ => null,
    };
}
