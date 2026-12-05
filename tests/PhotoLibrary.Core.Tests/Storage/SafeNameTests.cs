using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Core.Tests.Storage;

public class SafeNameTests
{
    // ----- User folder names -----

    [Fact]
    public void User_name_becomes_lower_case()
    {
        Assert.Equal("suhel", SafeName.ToFolderName("Suhel"));
    }

    [Theory]
    [InlineData("a@b c", "a_b_c")]
    [InlineData("anna+photos", "anna_photos")]
    [InlineData("../x", ".._x")]
    [InlineData("my.name-1_2", "my.name-1_2")]
    public void Unsafe_characters_in_user_name_become_underscore(string userName, string expected)
    {
        Assert.Equal(expected, SafeName.ToFolderName(userName));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".")]
    [InlineData("..")]
    public void Rejects_empty_or_dot_only_user_names(string userName)
    {
        Assert.Throws<ArgumentException>(() => SafeName.ToFolderName(userName));
    }

    [Fact]
    public void Windows_reserved_user_name_gets_an_underscore()
    {
        Assert.Equal("_con", SafeName.ToFolderName("con"));
    }

    // ----- File names from the client -----

    [Theory]
    [InlineData("../../evil.jpg")]
    [InlineData(@"C:\x\evil.jpg")]
    [InlineData("/etc/evil.jpg")]
    [InlineData(@"..\..\evil.jpg")]
    public void Client_folder_parts_are_removed(string clientFileName)
    {
        Assert.Equal("evil.jpg", SafeName.ToFileName(clientFileName));
    }

    [Theory]
    [InlineData("a:b?.jpg", "a_b_.jpg")]
    [InlineData("x<y>z|w*.png", "x_y_z_w_.png")]
    [InlineData("tab\there.jpg", "tab_here.jpg")]
    public void Windows_invalid_characters_become_underscore(string clientFileName, string expected)
    {
        Assert.Equal(expected, SafeName.ToFileName(clientFileName));
    }

    [Theory]
    [InlineData("CON.jpg", "_CON.jpg")]
    [InlineData("nul", "_nul")]
    [InlineData("com1.tar.gz", "_com1.tar.gz")]
    public void Windows_reserved_names_get_an_underscore(string clientFileName, string expected)
    {
        Assert.Equal(expected, SafeName.ToFileName(clientFileName));
    }

    [Theory]
    [InlineData("", "file")]
    [InlineData("   ", "file")]
    [InlineData(".jpg", "file.jpg")]
    [InlineData("../", "file")]
    public void Empty_name_becomes_file(string clientFileName, string expected)
    {
        Assert.Equal(expected, SafeName.ToFileName(clientFileName));
    }

    [Fact]
    public void Dots_and_spaces_at_the_end_are_removed()
    {
        Assert.Equal("photo.jpg", SafeName.ToFileName("photo.jpg. . "));
    }

    [Fact]
    public void Normal_names_are_not_changed()
    {
        Assert.Equal("IMG_20261205_143000 (copy).HEIC", SafeName.ToFileName("IMG_20261205_143000 (copy).HEIC"));
    }

    [Fact]
    public void Very_long_names_are_shortened_but_keep_the_extension()
    {
        var longName = new string('a', 300) + ".jpg";

        var result = SafeName.ToFileName(longName);

        Assert.Equal(new string('a', SafeName.MaxNameLength) + ".jpg", result);
    }
}
