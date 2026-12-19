using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Core.Tests.Storage;

/// <summary>The words of the "library not found" page (task 4.2b): easy English, the folder named, no library ids.</summary>
public class LibraryProblemTextsTests
{
    private const string Root = @"E:\Photos\Family";
    private const string IdX = "0123456789abcdef0123456789abcdef";
    private const string IdY = "fedcba9876543210fedcba9876543210";
    private static readonly DateTime Made = new(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc);

    private static readonly LibraryFolderFacts MissingFolder = new(Exists: false, IsEmpty: true, HasDatabase: false, MarkerReadResult.Missing);
    private static readonly LibraryFolderFacts EmptyFolder = new(Exists: true, IsEmpty: true, HasDatabase: false, MarkerReadResult.Missing);
    private static readonly LibraryFolderFacts OtherFiles = new(Exists: true, IsEmpty: false, HasDatabase: false, MarkerReadResult.Missing);
    private static readonly LibraryFolderFacts OtherLibrary = new(
        Exists: true, IsEmpty: false, HasDatabase: true, new MarkerReadResult(MarkerState.Found, new LibraryMarker(IdY, Made, 1)));

    private static LibraryProblemText Describe(LibraryFolderFacts folder, string? configuredId = IdX)
    {
        var decision = LibraryIdentityRules.Decide(Root, folder, configuredId);
        return LibraryProblemTexts.Describe(decision, folder, Root, recheckSeconds: 30);
    }

    [Fact]
    public void MissingFolder_SaysTheFolderIsNotThere_AndTheDiskMayNotBeConnected()
    {
        var text = Describe(MissingFolder);

        Assert.Equal(LibraryProblemTexts.NotFound, text.Reason);
        Assert.Equal("Your photo library was not found", text.Headline);
        Assert.Contains(@"in the folder E:\Photos\Family. That folder is not there.", text.Explanation);
        Assert.Contains("The disk may not be connected.", text.Explanation);
    }

    [Fact]
    public void EmptyFolder_SaysTheFolderIsEmpty()
    {
        Assert.Contains("That folder is empty.", Describe(EmptyFolder).Explanation);
    }

    [Fact]
    public void FolderWithOtherFiles_SaysThereIsNoLibraryInIt()
    {
        Assert.Contains("There is no photo library in that folder.", Describe(OtherFiles).Explanation);
    }

    [Fact]
    public void EveryNotFoundText_SaysNothingWasChanged_AndTheServerLooksAgainByItself()
    {
        var text = Describe(MissingFolder);

        Assert.Contains("did not change or make anything", text.Explanation);
        Assert.Contains(text.Steps, step => step.Contains("every 30 seconds") && step.Contains("do not need to restart"));
    }

    [Fact]
    public void AnotherLibrary_SaysSo_AndNamesTheFolder()
    {
        var text = Describe(OtherLibrary);

        Assert.Equal(LibraryProblemTexts.OtherLibrary, text.Reason);
        Assert.Equal("This folder holds a different library", text.Headline);
        Assert.Contains(Root, text.Explanation);
    }

    [Fact]
    public void BrokenMarker_TellsThePersonToPutTheFileBack_NotToMakeANewOne()
    {
        var folder = new LibraryFolderFacts(Exists: true, IsEmpty: false, HasDatabase: true,
            new MarkerReadResult(MarkerState.Broken, Problem: "The library marker file is not valid JSON."));

        var text = Describe(folder);

        Assert.Equal(LibraryProblemTexts.BrokenMarker, text.Reason);
        Assert.Contains("not valid JSON", text.Explanation);
        Assert.Contains(text.Steps, step => step.Contains("Put back the file photolibrary-library.json"));
        Assert.Contains(text.Steps, step => step.Contains("Do not make a new one"));
    }

    [Fact]
    public void UnreadableFolder_AsksForPermission()
    {
        var folder = new LibraryFolderFacts(Exists: true, IsEmpty: false, HasDatabase: false,
            new MarkerReadResult(MarkerState.Unreadable, Problem: "Access to the path is denied."));

        var text = Describe(folder, configuredId: null);

        Assert.Equal(LibraryProblemTexts.CannotRead, text.Reason);
        Assert.Contains("Access to the path is denied.", text.Explanation);
        Assert.Contains(text.Steps, step => step.Contains("permission"));
    }

    [Fact]
    public void NoText_ShowsALibraryId()
    {
        var all = new[] { Describe(MissingFolder), Describe(OtherLibrary) };

        foreach (var text in all)
        {
            var everything = text.Headline + text.Explanation + string.Join(" ", text.Steps);
            Assert.DoesNotContain(IdX, everything);
            Assert.DoesNotContain(IdY, everything);
        }
    }

    [Fact]
    public void TheRecheckTime_ComesFromTheSetting()
    {
        var decision = LibraryIdentityRules.Decide(Root, MissingFolder, IdX);

        var text = LibraryProblemTexts.Describe(decision, MissingFolder, Root, recheckSeconds: 90);

        Assert.Contains(text.Steps, step => step.Contains("every 90 seconds"));
    }

    [Fact]
    public void AnAnswerThatOpensTheLibrary_HasNoText()
    {
        var decision = LibraryIdentityRules.Decide(Root, MissingFolder, configuredId: null);

        Assert.Throws<ArgumentException>(() => LibraryProblemTexts.Describe(decision, MissingFolder, Root, 30));
    }
}
