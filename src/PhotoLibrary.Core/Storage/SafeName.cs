using System.Text;

namespace PhotoLibrary.Core.Storage;

/// <summary>
/// Turns names we do not control (user names, file names sent by a phone) into names that are
/// safe to use on disk. The rules follow Windows, because it is the strictest system: a library
/// made on Linux can then be copied to Windows without problems.
/// </summary>
public static class SafeName
{
    /// <summary>The longest name part we keep, without the extension.</summary>
    public const int MaxNameLength = 100;

    /// <summary>An extension longer than this is treated as part of the name.</summary>
    private const int MaxExtensionLength = 20;

    private const string FallbackFileName = "file";

    private static readonly char[] WindowsInvalidChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Makes the folder name for a user: lower case, and only a-z, 0-9, '.', '-' and '_'.
    /// Every other character becomes '_'. Example: "Suhel" becomes "suhel".
    /// </summary>
    public static string ToFolderName(string userName)
    {
        var trimmed = (userName ?? "").Trim().ToLowerInvariant();

        var builder = new StringBuilder(trimmed.Length);
        foreach (var c in trimmed)
        {
            var allowed = c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '-' or '_';
            builder.Append(allowed ? c : '_');
        }

        // Windows silently drops dots at the end of a folder name, so we drop them ourselves.
        var result = builder.ToString().TrimEnd('.');

        // "" or "." or ".." would point to the library folder itself or to its parent.
        if (result.Length == 0)
        {
            throw new ArgumentException($"The user name '{userName}' cannot be used as a folder name.", nameof(userName));
        }

        return IsWindowsReservedName(result) ? "_" + result : result;
    }

    /// <summary>
    /// Makes a safe file name from the name a client sent. Any folder part is removed, so the
    /// client can never choose where the file goes. Example: "../../IMG:1.jpg" becomes "IMG_1.jpg".
    /// </summary>
    public static string ToFileName(string clientFileName)
    {
        var name = clientFileName ?? "";

        // Keep only the part after the last '/' or '\'. We do not use Path.GetFileName here,
        // because on Windows it reads "a:b.jpg" as drive "a:" and would drop the "a".
        var lastSlash = name.LastIndexOfAny(['/', '\\']);
        if (lastSlash >= 0)
        {
            name = name[(lastSlash + 1)..];
        }

        var builder = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            var invalid = char.IsControl(c) || Array.IndexOf(WindowsInvalidChars, c) >= 0;
            builder.Append(invalid ? '_' : c);
        }

        // Windows drops spaces and dots at the end of a name, and spaces at the start cause confusion.
        name = builder.ToString().Trim().TrimEnd('.', ' ');

        var (baseName, extension) = SplitExtension(name);

        if (baseName.Length > MaxNameLength)
        {
            baseName = baseName[..MaxNameLength].TrimEnd('.', ' ');
        }

        if (baseName.Length == 0)
        {
            baseName = FallbackFileName;
        }

        if (IsWindowsReservedName(baseName))
        {
            baseName = "_" + baseName;
        }

        return baseName + extension;
    }

    /// <summary>
    /// Splits "photo.jpg" into ("photo", ".jpg"). A name with no dot, or with a very long
    /// "extension", has no extension.
    /// </summary>
    internal static (string BaseName, string Extension) SplitExtension(string fileName)
    {
        var lastDot = fileName.LastIndexOf('.');
        if (lastDot < 0 || fileName.Length - lastDot > MaxExtensionLength)
        {
            return (fileName, "");
        }

        return (fileName[..lastDot], fileName[lastDot..]);
    }

    /// <summary>
    /// Windows does not allow names like "CON" or "nul.txt": the part before the first dot counts.
    /// </summary>
    private static bool IsWindowsReservedName(string name)
    {
        var firstDot = name.IndexOf('.');
        var stem = firstDot < 0 ? name : name[..firstDot];
        return WindowsReservedNames.Contains(stem.TrimEnd(' '));
    }
}
