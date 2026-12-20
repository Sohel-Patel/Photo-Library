using PhotoLibrary.Core.Accounts;

namespace PhotoLibrary.Core.Tests.Accounts;

/// <summary>The rules for the name of a new family account (task 4.6b, rule 10 of the plan).</summary>
public sealed class MemberNameRulesTests
{
    private static MemberNameProblem? Check(string? name, params string[] others) =>
        MemberNameRules.Check(name, "admin", ["admin", .. others]);

    [Theory]
    [InlineData("Anna")]
    [InlineData("Anna B")]
    [InlineData("a.b-c_d")]
    [InlineData("123")]
    [InlineData("  Anna  ")] // trimmed
    public void MemberNameRules_AGoodName_IsFine(string name) => Assert.Null(Check(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ab")]
    [InlineData(" a ")]
    public void MemberNameRules_LessThanThreeCharacters_IsTooShort(string? name) =>
        Assert.Equal(MemberNameProblem.TooShort, Check(name));

    [Fact]
    public void MemberNameRules_ThirtyTwoCharacters_IsFine_ThirtyThreeIsTooLong()
    {
        Assert.Null(Check(new string('a', 32)));
        Assert.Equal(MemberNameProblem.TooLong, Check(new string('a', 33)));
    }

    [Theory]
    [InlineData("anna/b")]
    [InlineData("anna\\b")]
    [InlineData("..\\x")]
    [InlineData("anna:b")]
    [InlineData("anna@home")]
    [InlineData("anna\tb")]
    [InlineData("anna\nb")]
    [InlineData("<b>")]
    [InlineData("Åsa")] // letters outside a to z would all become "_" in the folder name
    [InlineData("李明李")]
    [InlineData("😀😀😀")]
    public void MemberNameRules_OtherCharacters_AreRefused(string name) =>
        Assert.Equal(MemberNameProblem.BadCharacters, Check(name));

    [Theory]
    [InlineData("...")]
    [InlineData("___")] // no letter or digit: nothing to recognise the person by
    [InlineData("- -")]
    public void MemberNameRules_ANameWithNoLetterOrDigit_IsRefused(string name) =>
        Assert.Equal(MemberNameProblem.BadCharacters, Check(name));

    [Theory]
    [InlineData("admin")]
    [InlineData("Admin")]
    [InlineData("  ADMIN ")]
    public void MemberNameRules_TheAdminsName_IsRefused(string name) =>
        Assert.Equal(MemberNameProblem.AdminName, Check(name));

    [Theory]
    [InlineData("anna")]
    [InlineData("ANNA")]
    [InlineData(" Anna ")]
    public void MemberNameRules_ANameAnotherAccountHas_IsTaken_WhateverTheCase(string name) =>
        Assert.Equal(MemberNameProblem.Taken, Check(name, "Anna"));

    [Theory]
    [InlineData("anna_b", "Anna B")] // space and "_" both become "_"
    [InlineData("Anna B", "anna_b")]
    [InlineData("anna b", "anna?b")]
    [InlineData("anna.", "anna")] // Windows drops a dot at the end of a folder name
    [InlineData("a b c", "a_b_c")]
    public void MemberNameRules_ADifferentNameWithTheSameFolder_IsRefused(string name, string existing) =>
        Assert.Equal(MemberNameProblem.SameFolder, Check(name, existing));

    [Fact]
    public void MemberNameRules_TheFolderOfTheAdmin_CountsToo() =>
        Assert.Equal(MemberNameProblem.SameFolder, MemberNameRules.Check("ad min", "ad_min", ["ad_min"]));

    [Fact]
    public void MemberNameRules_AnExistingNameThatMakesNoFolder_DoesNotBreakTheCheck() =>
        Assert.Null(Check("anna", "..."));

    [Fact]
    public void MemberNameRules_EveryProblem_HasItsOwnWords()
    {
        var words = Enum.GetValues<MemberNameProblem>().Select(MemberNameRules.MessageFor).ToList();

        Assert.Equal(words.Count, words.Distinct().Count());
        Assert.All(words, w => Assert.EndsWith(".", w));
        Assert.Contains("too close to the name of another account", MemberNameRules.MessageFor(MemberNameProblem.SameFolder));
    }
}
