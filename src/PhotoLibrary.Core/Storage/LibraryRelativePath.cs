using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace PhotoLibrary.Core.Storage;

/// <summary>
/// The parts of a library path as it is saved in the database, for example
/// "library/suhel/2026/12/IMG_0001.jpg": user folder "suhel", year 2026, month 12, file "IMG_0001.jpg".
/// <para>
/// This is the only shape <see cref="LibraryPathBuilder"/> ever makes. A path with any other shape was
/// not made by the server, so the startup check does not touch it.
/// </para>
/// </summary>
public sealed record LibraryRelativePath(string UserFolder, int Year, int Month, string FileName)
{
    private const string LibraryFolder = "library";

    /// <summary>Reads the parts. Only reads the text; does not look at the disk.</summary>
    /// <param name="relativePath">The path with '/' between the parts, as <see cref="StorageLayout.ToRelativePath"/> gives it.</param>
    public static bool TryParse(string? relativePath, [NotNullWhen(true)] out LibraryRelativePath? result)
    {
        result = null;
        var parts = (relativePath ?? "").Split('/');

        // library / user / yyyy / MM / file
        if (parts.Length != 5 || parts[0] != LibraryFolder || parts.Any(part => part.Length == 0 || part is "." or ".."))
        {
            return false;
        }

        if (!TryReadNumber(parts[2], digits: 4, out var year) || year < 1
            || !TryReadNumber(parts[3], digits: 2, out var month) || month is < 1 or > 12)
        {
            return false;
        }

        result = new LibraryRelativePath(parts[1], year, month, parts[4]);
        return true;
    }

    /// <summary>Exactly <paramref name="digits"/> digits 0-9, for example "2026" or "07".</summary>
    private static bool TryReadNumber(string text, int digits, out int number)
    {
        number = 0;
        return text.Length == digits
               && text.All(char.IsAsciiDigit)
               && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number);
    }
}
