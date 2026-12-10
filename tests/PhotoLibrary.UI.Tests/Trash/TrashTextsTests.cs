using PhotoLibrary.UI.Tests.Styles;
using PhotoLibrary.UI.Trash;

namespace PhotoLibrary.UI.Tests.Trash;

/// <summary>The sentences on the Trash page that depend on a number.</summary>
public sealed class TrashTextsTests
{
    [Theory]
    [InlineData(29, "29 days left")]
    [InlineData(2, "2 days left")]
    [InlineData(1, "1 day left")]
    [InlineData(0, "Less than 1 day left")]
    public void DaysLeft_IsShownInPlainWords(int days, string expected) =>
        Assert.Equal(expected, TrashTexts.DaysLeft(days));

    [Theory]
    [InlineData(0, "0 items")]
    [InlineData(1, "1 item")]
    [InlineData(12, "12 items")]
    public void ItemCount_UsesOneItemOrManyItems(int count, string expected) =>
        Assert.Equal(expected, TrashTexts.ItemCount(count));

    [Fact]
    public void Explanation_NamesTheNumberOfDaysFromTheServer()
    {
        Assert.Equal("Items are deleted forever 30 days after you move them here.", TrashTexts.Explanation(30));
        Assert.Equal("Items are deleted forever 7 days after you move them here.", TrashTexts.Explanation(7));
        Assert.Equal("Items are deleted forever 1 day after you move them here.", TrashTexts.Explanation(1));
    }

    [Fact]
    public void EmptyQuestion_SaysHowManyItemsWillBeDeleted()
    {
        Assert.StartsWith("5 items will be deleted forever.", TrashTexts.EmptyQuestion(5));
        Assert.StartsWith("1 item will be deleted forever.", TrashTexts.EmptyQuestion(1));
    }

    [Fact]
    public void EmptyTrashQuestion_SaysTheyWillNotBeBackedUpAgain()
    {
        Assert.Equal(
            "5 items will be deleted forever. They will not be backed up again from your phone. This cannot be undone.",
            TrashTexts.EmptyQuestion(5));
        Assert.Equal(
            "1 item will be deleted forever. It will not be backed up again from your phone. This cannot be undone.",
            TrashTexts.EmptyQuestion(1));
    }

    [Fact]
    public void DeleteForeverQuestion_SaysItWillNotBeBackedUpAgain()
    {
        // The question is written in the page's markup, so the test reads that file as text.
        var markup = RepoFiles.Read("src", "PhotoLibrary.UI", "Components", "Trash", "TrashGrid.razor");

        Assert.Contains(
            "Message=\"This photo will be deleted from the server. It will not be backed up again from your phone. This cannot be undone.\"",
            markup);
    }
}
