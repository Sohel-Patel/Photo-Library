using System.Text.Json.Nodes;
using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Core.Tests.Storage;

public class LibraryMarkerTests
{
    private const string IdA = "0123456789abcdef0123456789abcdef";
    private static readonly DateTime Now = new(2026, 12, 19, 10, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void MarkerFile_IsInTheTopOfTheStorageRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "Photos");

        Assert.Equal(Path.Combine(root, "photolibrary-library.json"), new StorageLayout(root).MarkerFile);
    }

    [Fact]
    public void NewId_Is32HexCharacters_AndNewEachTime()
    {
        var first = LibraryMarker.NewId();

        Assert.True(LibraryMarker.IsValidId(first));
        Assert.Equal(32, first.Length);
        Assert.NotEqual(first, LibraryMarker.NewId());
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789ABCDEF0123456789ABCDEF", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("0123456789abcdef0123456789abcde", false)] // 31 characters
    [InlineData("0123456789abcdef0123456789abcdef0", false)] // 33 characters
    [InlineData("0123456789abcdef0123456789abcdeg", false)] // "g" is not hex
    [InlineData("01234567-89ab-cdef-0123-456789abcdef", false)] // a Guid with dashes
    public void OnlyExactly32HexCharacters_AreALibraryId(string? id, bool valid)
    {
        Assert.Equal(valid, LibraryMarker.IsValidId(id));
    }

    [Fact]
    public async Task NewMarker_IsWrittenAndReadBack()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(temp.Path);
        var layout = new StorageLayout(temp.Path);

        var made = await LibraryMarker.CreateAsync(layout, IdA, Now, CancellationToken.None);
        var read = await LibraryMarker.ReadAsync(layout, CancellationToken.None);

        Assert.Equal(MarkerState.Found, read.State);
        Assert.Equal(made, read.Marker);
        Assert.Equal(IdA, read.Marker!.LibraryId);
        Assert.Equal(Now, read.Marker.CreatedUtc);
        Assert.Equal(1, read.Marker.Format);

        // The file has the plan's three names, and the temp file was renamed, not left behind.
        var json = JsonNode.Parse(await File.ReadAllTextAsync(layout.MarkerFile))!.AsObject();
        Assert.Equal(IdA, (string?)json["libraryId"]);
        Assert.Equal(1, (int)json["format"]!);
        Assert.True(json.ContainsKey("createdUtc"));
        Assert.Equal([layout.MarkerFile], Directory.GetFiles(temp.Path));
    }

    [Fact]
    public async Task NewMarker_SavesTheIdInSmallLetters()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(temp.Path);
        var layout = new StorageLayout(temp.Path);

        var made = await LibraryMarker.CreateAsync(layout, IdA.ToUpperInvariant(), Now, CancellationToken.None);

        Assert.Equal(IdA, made.LibraryId);
    }

    [Fact]
    public async Task NewMarker_WithABadId_IsNotWritten()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(temp.Path);
        var layout = new StorageLayout(temp.Path);

        await Assert.ThrowsAsync<ArgumentException>(() => LibraryMarker.CreateAsync(layout, "not-an-id", Now, CancellationToken.None));

        Assert.False(File.Exists(layout.MarkerFile));
    }

    [Fact]
    public async Task Marker_IsNeverOverwritten()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(temp.Path);
        var layout = new StorageLayout(temp.Path);
        await LibraryMarker.CreateAsync(layout, IdA, Now, CancellationToken.None);
        var before = await File.ReadAllTextAsync(layout.MarkerFile);

        await Assert.ThrowsAsync<LibraryMarkerExistsException>(() =>
            LibraryMarker.CreateAsync(layout, LibraryMarker.NewId(), Now.AddDays(1), CancellationToken.None));

        Assert.Equal(before, await File.ReadAllTextAsync(layout.MarkerFile));
        Assert.Equal([layout.MarkerFile], Directory.GetFiles(temp.Path)); // no temp file left either
    }

    [Fact]
    public async Task EvenABrokenMarker_IsNeverOverwritten()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(temp.Path);
        var layout = new StorageLayout(temp.Path);
        await File.WriteAllTextAsync(layout.MarkerFile, "{ broken");

        await Assert.ThrowsAsync<LibraryMarkerExistsException>(() =>
            LibraryMarker.CreateAsync(layout, IdA, Now, CancellationToken.None));

        Assert.Equal("{ broken", await File.ReadAllTextAsync(layout.MarkerFile));
    }

    [Fact]
    public async Task FolderWithoutMarker_IsMissing()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(temp.Path);

        var read = await LibraryMarker.ReadAsync(new StorageLayout(temp.Path), CancellationToken.None);

        Assert.Equal(MarkerState.Missing, read.State);
        Assert.Null(read.Marker);
    }

    [Fact]
    public async Task MissingFolder_IsMissing_AndReadingMakesNothing()
    {
        using var temp = new TempFolder(); // never created

        var read = await LibraryMarker.ReadAsync(new StorageLayout(temp.Path), CancellationToken.None);

        Assert.Equal(MarkerState.Missing, read.State);
        Assert.False(Directory.Exists(temp.Path));
    }

    [Theory]
    [InlineData("{ \"libraryId\": ", "not valid JSON")]
    [InlineData("", "not valid JSON")]
    [InlineData("null", "empty")]
    [InlineData("{ \"libraryId\": \"0123456789abcdef0123456789abcdef\", \"createdUtc\": \"2026-12-19T10:30:00Z\" }", "format 0 is not known")]
    [InlineData("{ \"libraryId\": \"short\", \"createdUtc\": \"2026-12-19T10:30:00Z\", \"format\": 1 }", "not 32 hex characters")]
    [InlineData("{ \"createdUtc\": \"2026-12-19T10:30:00Z\", \"format\": 1 }", "not 32 hex characters")]
    [InlineData("{ \"libraryId\": \"0123456789abcdef0123456789abcdef\", \"createdUtc\": \"2026-12-19T10:30:00Z\", \"format\": 2 }", "newer version")]
    public async Task ABrokenMarkerFile_IsBroken_NotMissing(string text, string problem)
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(temp.Path);
        var layout = new StorageLayout(temp.Path);
        await File.WriteAllTextAsync(layout.MarkerFile, text);

        var read = await LibraryMarker.ReadAsync(layout, CancellationToken.None);

        Assert.Equal(MarkerState.Broken, read.State);
        Assert.Null(read.Marker);
        Assert.Contains(problem, read.Problem);
        Assert.Contains(layout.MarkerFile, read.Problem);
    }

    [Fact]
    public async Task AFolderWithTheMarkerName_IsBroken_NotMissing()
    {
        // A folder has the marker's name: it can never be read, and it is no "missing marker" (that would make a new id).
        using var temp = new TempFolder();
        var layout = new StorageLayout(temp.Path);
        Directory.CreateDirectory(layout.MarkerFile);

        var read = await LibraryMarker.ReadAsync(layout, CancellationToken.None);

        Assert.Equal(MarkerState.Broken, read.State);
        Assert.Contains("a folder, not a file", read.Problem);
    }
}
