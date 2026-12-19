using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Core.Tests.Storage;

/// <summary>
/// One test per row of the table in docs/tasks/4.0-phase-4a-overview.md (task 4.2a), plus the broken and unreadable marker.
/// The folder facts are made by hand here; the tests at the end read them from real temp folders.
/// </summary>
public class LibraryIdentityRulesTests
{
    private const string Root = @"D:\PhotoLibrary";
    private const string IdX = "0123456789abcdef0123456789abcdef";
    private const string IdY = "fedcba9876543210fedcba9876543210";
    private const string NewId = "aaaaaaaabbbbbbbbccccccccdddddddd";

    private static readonly DateTime Made = new(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc);

    private static LibraryFolderFacts WithMarker(string id, bool hasDatabase = true) =>
        new(Exists: true, IsEmpty: false, hasDatabase, new MarkerReadResult(MarkerState.Found, new LibraryMarker(id, Made, 1)));

    private static readonly LibraryFolderFacts MissingFolder = new(Exists: false, IsEmpty: true, HasDatabase: false, MarkerReadResult.Missing);
    private static readonly LibraryFolderFacts EmptyFolder = new(Exists: true, IsEmpty: true, HasDatabase: false, MarkerReadResult.Missing);
    private static readonly LibraryFolderFacts OtherFilesFolder = new(Exists: true, IsEmpty: false, HasDatabase: false, MarkerReadResult.Missing);
    private static readonly LibraryFolderFacts OldLibrary = new(Exists: true, IsEmpty: false, HasDatabase: true, MarkerReadResult.Missing);

    private static LibraryIdentityDecision Decide(LibraryFolderFacts folder, string? configuredId) =>
        LibraryIdentityRules.Decide(Root, folder, configuredId, () => NewId);

    [Fact]
    public void MarkerAndConfigNameTheSameLibrary_IsOk()
    {
        var decision = Decide(WithMarker(IdX), IdX);

        Assert.Equal(LibraryIdentityAnswer.Ok, decision.Answer);
        Assert.Equal(IdX, decision.LibraryId);
        Assert.False(decision.IsRefusal);
        Assert.False(decision.WritesConfig);
        Assert.False(decision.MakesMarker);
    }

    [Fact]
    public void SameId_InCapitalLetters_IsStillOk()
    {
        Assert.Equal(LibraryIdentityAnswer.Ok, Decide(WithMarker(IdX), IdX.ToUpperInvariant()).Answer);
    }

    [Fact]
    public void MarkerOfAnotherLibrary_IsRefused()
    {
        var decision = Decide(WithMarker(IdX), IdY);

        Assert.Equal(LibraryIdentityAnswer.RefuseOtherLibrary, decision.Answer);
        Assert.True(decision.IsRefusal);
        Assert.Null(decision.LibraryId);
        Assert.Contains("This folder holds a different library", decision.Message);
        Assert.Contains(IdX, decision.Message);
        Assert.Contains(IdY, decision.Message);
    }

    [Fact]
    public void MarkerButNoIdInConfig_IsAdopted()
    {
        var decision = Decide(WithMarker(IdX), configuredId: null);

        Assert.Equal(LibraryIdentityAnswer.Adopt, decision.Answer);
        Assert.Equal(IdX, decision.LibraryId); // the folder's own id, never a new one
        Assert.True(decision.WritesConfig);
        Assert.False(decision.MakesMarker);
    }

    [Fact]
    public void CopiedFolder_WithAnEmptyIdInConfig_IsAdopted()
    {
        // A copied folder (or the first start after an update): "LibraryId": "" counts as no id.
        Assert.Equal(LibraryIdentityAnswer.Adopt, Decide(WithMarker(IdX), configuredId: "").Answer);
    }

    [Fact]
    public void OldLibraryWithoutMarker_AndNoIdInConfig_IsUpgradedOnce()
    {
        var decision = Decide(OldLibrary, configuredId: null);

        Assert.Equal(LibraryIdentityAnswer.UpgradeOldLibrary, decision.Answer);
        Assert.Equal(NewId, decision.LibraryId);
        Assert.True(decision.MakesMarker);
        Assert.True(decision.WritesConfig);
    }

    [Fact]
    public void IdInConfig_ButFolderMissing_IsLibraryNotFound()
    {
        var decision = Decide(MissingFolder, IdX);

        Assert.Equal(LibraryIdentityAnswer.RefuseNotFound, decision.Answer);
        Assert.True(decision.IsRefusal);
        Assert.False(decision.MakesMarker);
        Assert.Contains("Library not found", decision.Message);
        Assert.Contains("The disk may not be connected", decision.Message);
        Assert.Contains("does not exist", decision.Message);
        Assert.Contains(Root, decision.Message);
    }

    [Fact]
    public void IdInConfig_ButFolderEmpty_IsLibraryNotFound()
    {
        var decision = Decide(EmptyFolder, IdX);

        Assert.Equal(LibraryIdentityAnswer.RefuseNotFound, decision.Answer);
        Assert.Contains("is empty", decision.Message);
    }

    [Fact]
    public void IdInConfig_ButFolderHoldsSomethingElse_IsLibraryNotFound()
    {
        Assert.Equal(LibraryIdentityAnswer.RefuseNotFound, Decide(OtherFilesFolder, IdX).Answer);
    }

    [Fact]
    public void IdInConfig_ButFolderHoldsAnOldLibraryWithoutMarker_IsNotUpgraded()
    {
        // With an id in the config, the server knows which library it wants. An unmarked library is not that one.
        var decision = Decide(OldLibrary, IdX);

        Assert.Equal(LibraryIdentityAnswer.RefuseNotFound, decision.Answer);
        Assert.False(decision.MakesMarker);
    }

    [Fact]
    public void MissingFolder_AndNoIdInConfig_IsANewLibrary()
    {
        var decision = Decide(MissingFolder, configuredId: null);

        Assert.Equal(LibraryIdentityAnswer.NewLibrary, decision.Answer);
        Assert.Equal(NewId, decision.LibraryId);
        Assert.True(decision.MakesMarker);
        Assert.True(decision.WritesConfig);
    }

    [Fact]
    public void EmptyFolder_AndNoIdInConfig_IsANewLibrary()
    {
        Assert.Equal(LibraryIdentityAnswer.NewLibrary, Decide(EmptyFolder, configuredId: null).Answer);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(IdX)]
    public void BrokenMarker_IsRefused_AndNeverGetsANewId(string? configuredId)
    {
        var broken = new LibraryFolderFacts(true, false, true, new MarkerReadResult(MarkerState.Broken, Problem: "The marker is broken."));

        var decision = Decide(broken, configuredId);

        Assert.Equal(LibraryIdentityAnswer.RefuseBrokenMarker, decision.Answer);
        Assert.True(decision.IsRefusal);
        Assert.Null(decision.LibraryId);
        Assert.False(decision.MakesMarker);
        Assert.Contains("The marker is broken.", decision.Message);
    }

    [Fact]
    public void UnreadableMarker_IsRefused()
    {
        var unreadable = new LibraryFolderFacts(true, false, false, new MarkerReadResult(MarkerState.Unreadable, Problem: "No access."));

        var decision = Decide(unreadable, configuredId: null);

        Assert.Equal(LibraryIdentityAnswer.RefuseCannotRead, decision.Answer);
        Assert.True(decision.IsRefusal);
        Assert.Contains("No access.", decision.Message);
    }

    [Fact]
    public void WithoutATestId_ANewLibraryGetsARealRandomId()
    {
        var decision = LibraryIdentityRules.Decide(Root, EmptyFolder, configuredId: null);

        Assert.True(LibraryMarker.IsValidId(decision.LibraryId));
    }

    // From here: the facts are read from real temp folders (never .devdata).

    [Fact]
    public async Task ReadingTheFacts_OfAMissingFolder_MakesNothing()
    {
        using var temp = new TempFolder(); // never created
        var layout = new StorageLayout(temp.Path);

        var facts = await LibraryFolderFacts.ReadAsync(layout, CancellationToken.None);
        var decision = LibraryIdentityRules.Decide(layout.Root, facts, IdX);

        Assert.False(facts.Exists);
        Assert.Equal(LibraryIdentityAnswer.RefuseNotFound, decision.Answer);
        Assert.False(Directory.Exists(temp.Path));
    }

    [Fact]
    public async Task OldLibraryOnDisk_IsUpgraded_AndTheNextStartIsOk()
    {
        // A folder like .devdata (a copy is made here in a temp folder): data/library.db and no marker.
        using var temp = new TempFolder();
        var layout = new StorageLayout(temp.Path);
        Directory.CreateDirectory(layout.Data);
        await File.WriteAllTextAsync(layout.DatabaseFile, "pretend database");

        var first = LibraryIdentityRules.Decide(layout.Root, await LibraryFolderFacts.ReadAsync(layout, CancellationToken.None), null);
        Assert.Equal(LibraryIdentityAnswer.UpgradeOldLibrary, first.Answer);
        Assert.Empty(Directory.GetFiles(temp.Path)); // deciding wrote nothing

        // What 4.2b will do with the answer: make the marker and write the same id into the config.
        await LibraryMarker.CreateAsync(layout, first.LibraryId!, Made, CancellationToken.None);

        var next = LibraryIdentityRules.Decide(layout.Root, await LibraryFolderFacts.ReadAsync(layout, CancellationToken.None), first.LibraryId);
        Assert.Equal(LibraryIdentityAnswer.Ok, next.Answer);
        Assert.Equal(first.LibraryId, next.LibraryId);
    }

    [Fact]
    public async Task MovedLibrary_IsOk_BecauseTheMarkerMovesWithIt()
    {
        // The manual move of the README: copy the folder, point StorageRoot at the copy. The id in the config stays.
        using var temp = new TempFolder();
        var oldPlace = new StorageLayout(Path.Combine(temp.Path, "old"));
        var newPlace = new StorageLayout(Path.Combine(temp.Path, "new"));
        Directory.CreateDirectory(oldPlace.Data);
        await File.WriteAllTextAsync(oldPlace.DatabaseFile, "pretend database");
        await LibraryMarker.CreateAsync(oldPlace, IdX, Made, CancellationToken.None);

        Directory.CreateDirectory(newPlace.Data);
        File.Copy(oldPlace.DatabaseFile, newPlace.DatabaseFile);
        File.Copy(oldPlace.MarkerFile, newPlace.MarkerFile);

        var decision = LibraryIdentityRules.Decide(newPlace.Root, await LibraryFolderFacts.ReadAsync(newPlace, CancellationToken.None), IdX);

        Assert.Equal(LibraryIdentityAnswer.Ok, decision.Answer);
    }

    [Fact]
    public async Task BrokenMarkerOnDisk_IsARefusal_NotANewId()
    {
        using var temp = new TempFolder();
        var layout = new StorageLayout(temp.Path);
        Directory.CreateDirectory(layout.Data);
        await File.WriteAllTextAsync(layout.DatabaseFile, "pretend database");
        await File.WriteAllTextAsync(layout.MarkerFile, "{ \"libraryId\": \"half");

        var decision = LibraryIdentityRules.Decide(layout.Root, await LibraryFolderFacts.ReadAsync(layout, CancellationToken.None), null);

        Assert.Equal(LibraryIdentityAnswer.RefuseBrokenMarker, decision.Answer);
        Assert.Equal("{ \"libraryId\": \"half", await File.ReadAllTextAsync(layout.MarkerFile));
    }
}
