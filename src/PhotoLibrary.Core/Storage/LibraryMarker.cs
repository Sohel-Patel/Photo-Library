using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PhotoLibrary.Core.Storage;

/// <summary>What reading the marker file of a library folder found.</summary>
public enum MarkerState
{
    /// <summary>There is no marker file (or the folder itself is missing).</summary>
    Missing,

    /// <summary>A good marker file: <see cref="MarkerReadResult.Marker"/> has the library id.</summary>
    Found,

    /// <summary>The marker file is there, but it is not a marker this version can read (see the problem text).</summary>
    Broken,

    /// <summary>The server may not read the marker file or its folder.</summary>
    Unreadable,
}

/// <summary>The result of <see cref="LibraryMarker.ReadAsync"/>.</summary>
/// <param name="Marker">The marker, only when <paramref name="State"/> is <see cref="MarkerState.Found"/>.</param>
/// <param name="Problem">What is wrong, in plain English, for <see cref="MarkerState.Broken"/> and <see cref="MarkerState.Unreadable"/>.</param>
public sealed record MarkerReadResult(MarkerState State, LibraryMarker? Marker = null, string? Problem = null)
{
    public static MarkerReadResult Missing { get; } = new(MarkerState.Missing);
}

/// <summary>
/// The small "this is library X" file in the top of every library folder (<see cref="StorageLayout.MarkerFile"/>):
/// <c>{ "libraryId": "&lt;32 hex&gt;", "createdUtc": "...", "format": 1 }</c>.
/// The same id is saved in the config file (<c>LibraryId</c>). Because the file travels with the folder, the server can
/// tell "the right library", "the disk is not connected" and "a different library" apart (task 4.2,
/// <see cref="LibraryIdentityRules"/>). A marker is made once and never changed or overwritten.
/// </summary>
public sealed record LibraryMarker(string LibraryId, DateTime CreatedUtc, int Format)
{
    /// <summary>The only marker format so far. A higher number was written by a newer version of the server.</summary>
    public const int CurrentFormat = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>A new random library id: 32 small hex characters (a Guid without dashes).</summary>
    public static string NewId() => Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

    /// <summary>True for exactly 32 hex characters (0-9, a-f, A-F). Nothing else is a library id.</summary>
    public static bool IsValidId(string? id) => id is { Length: 32 } && id.All(char.IsAsciiHexDigit);

    /// <summary>Two library ids are the same library (small and capital letters count as the same).</summary>
    public static bool SameId(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the marker of <paramref name="layout"/>. Only reads: it never makes or changes anything.</summary>
    public static async Task<MarkerReadResult> ReadAsync(StorageLayout layout, CancellationToken cancellationToken)
    {
        var file = layout.MarkerFile;
        string text;
        try
        {
            if (Directory.Exists(file))
            {
                return Broken(file, "it is a folder, not a file");
            }

            if (!File.Exists(file))
            {
                // File.Exists is also false when the folder cannot be read. Say so, instead of "no marker".
                return CanListFolder(layout.Root) ? MarkerReadResult.Missing : Unreadable(file, null);
            }

            text = await File.ReadAllTextAsync(file, cancellationToken);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return Unreadable(file, ex.Message);
        }

        return Parse(file, text);
    }

    /// <summary>
    /// Makes a NEW marker with <paramref name="libraryId"/> in the library folder (the folder must exist): the id that
    /// <see cref="LibraryIdentityRules.Decide"/> chose, or <see cref="NewId"/>. It never overwrites a marker:
    /// when one is already there this fails, so a library can never get a second id.
    /// The file is written to a temp file first and then renamed, so a power cut never leaves half a marker.
    /// </summary>
    /// <exception cref="LibraryMarkerExistsException">The folder already has a marker.</exception>
    /// <exception cref="IOException">The file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The server may not write in the folder.</exception>
    /// <exception cref="ArgumentException"><paramref name="libraryId"/> is not 32 hex characters.</exception>
    public static async Task<LibraryMarker> CreateAsync(
        StorageLayout layout, string libraryId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (!IsValidId(libraryId))
        {
            throw new ArgumentException($"A library id must be 32 hex characters, but it is '{libraryId}'.", nameof(libraryId));
        }

        var file = layout.MarkerFile;
        if (File.Exists(file))
        {
            throw new LibraryMarkerExistsException(file);
        }

        var marker = new LibraryMarker(libraryId.ToLowerInvariant(), DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), CurrentFormat);
        var tempFile = $"{file}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(tempFile, JsonSerializer.Serialize(marker, JsonOptions), cancellationToken);

            // overwrite: false. If another start made a marker in the meantime, the rename fails and that marker stays.
            File.Move(tempFile, file, overwrite: false);
        }
        catch (IOException) when (File.Exists(file))
        {
            throw new LibraryMarkerExistsException(file);
        }
        finally
        {
            TryDelete(tempFile);
        }

        return marker;
    }

    /// <summary>Reads the text of a marker file. Anything that is not a good format-1 marker is Broken, never a new id.</summary>
    internal static MarkerReadResult Parse(string file, string text)
    {
        LibraryMarker? marker;
        try
        {
            marker = JsonSerializer.Deserialize<LibraryMarker>(text, JsonOptions);
        }
        catch (JsonException)
        {
            return Broken(file, "it is not valid JSON");
        }

        if (marker is null)
        {
            return Broken(file, "it is empty");
        }

        if (marker.Format > CurrentFormat)
        {
            return Broken(file, $"it was written by a newer version of the server (format {marker.Format}). Install the newer version");
        }

        if (marker.Format != CurrentFormat)
        {
            return Broken(file, $"its format {marker.Format} is not known");
        }

        if (!IsValidId(marker.LibraryId))
        {
            return Broken(file, "its libraryId is not 32 hex characters");
        }

        return new MarkerReadResult(MarkerState.Found, marker);
    }

    private static bool CanListFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return true; // a missing folder simply has no marker
        }

        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
            entries.MoveNext();
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private static MarkerReadResult Broken(string file, string why) =>
        new(MarkerState.Broken, Problem: $"The library marker file '{file}' cannot be used: {why}.");

    private static MarkerReadResult Unreadable(string file, string? why) =>
        new(MarkerState.Unreadable, Problem: $"The server may not read the library marker file '{file}'." + (why is null ? "" : $" {why}"));

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only a leftover temp file; nothing reads it.
        }
    }
}

/// <summary>A library folder already has a marker, so no new one is made (a library never gets a second id).</summary>
public sealed class LibraryMarkerExistsException(string file)
    : IOException($"The library marker file '{file}' already exists. It is never overwritten.");
