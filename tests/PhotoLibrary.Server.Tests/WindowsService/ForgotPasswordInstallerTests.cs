using System.Text.RegularExpressions;
using PhotoLibrary.Server.Maintenance;

namespace PhotoLibrary.Server.Tests.WindowsService;

/// <summary>
/// Task 4.10e: the Start menu entry of the admin password reset in the installer, and the README's "Forgot the admin password",
/// read as text. The names in the README must be the names the installer and the pages really use.
/// </summary>
public sealed class ForgotPasswordInstallerTests
{
    private static string Iss() => RepoFiles.Read("deploy", "windows", "PhotoLibrary.iss");

    private static string Readme() => RepoFiles.Read("README.md");

    private static string Define(string name)
    {
        var match = Regex.Match(Iss(), $@"^#define {name} ""([^""]*)""", RegexOptions.Multiline);
        Assert.True(match.Success, $"#define {name} is missing");
        return match.Groups[1].Value;
    }

    private static string[] Section(string name)
    {
        var lines = Iss().Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        var start = Array.IndexOf(lines, $"[{name}]");
        return start < 0 ? [] : lines.Skip(start + 1).TakeWhile(line => !line.StartsWith('[')).ToArray();
    }

    [Fact]
    public void Installer_HasAStartMenuEntryForTheReset()
    {
        Assert.Equal("Reset the admin password", Define("ResetShortcutName"));
        Assert.Equal(AdminPasswordReset.Command, Define("ResetCommand")); // the word the server's Program.cs looks for

        var entry = Assert.Single(Section("Icons"), line => line.StartsWith("Name:", StringComparison.Ordinal));
        Assert.Contains(@"Name: ""{group}\{#ResetShortcutName}""", entry, StringComparison.Ordinal);
        Assert.Contains(@"Filename: ""{app}\{#ExeName}""", entry, StringComparison.Ordinal);
        Assert.Contains(@"Parameters: ""{#ResetCommand}""", entry, StringComparison.Ordinal);
        Assert.Contains("DefaultGroupName={#AppName}", Iss(), StringComparison.Ordinal);
    }

    [Fact]
    public void Uninstall_RemovesTheStartMenuEntry()
    {
        // Inno Setup removes what [Icons] made, unless a flag says not to.
        var entry = Assert.Single(Section("Icons"), line => line.StartsWith("Name:", StringComparison.Ordinal));
        Assert.DoesNotContain("uninsneveruninstall", entry, StringComparison.Ordinal);
    }

    [Fact]
    public void Readme_NamesTheStartMenuEntryAsTheInstallerDoes()
    {
        var readme = Readme();

        Assert.Contains($"**{Define("ResetShortcutName")}**", readme, StringComparison.Ordinal);
        Assert.Contains($"**{Define("AppName")}**", readme, StringComparison.Ordinal);
        Assert.Contains("**Forgot the admin password.**", readme, StringComparison.Ordinal);
    }

    [Fact]
    public void Readme_ForgotPasswordWords_EqualThePages()
    {
        var readme = Readme();
        var names = new (string Text, string[] File)[]
        {
            ("Forgot password?", ["src", "PhotoLibrary.UI", "Components", "LoginForm.razor"]),
            ("Set new password", ["src", "PhotoLibrary.Web", "Pages", "ForgotPasswordPage.razor"]),
            ("I have written the new code down", ["src", "PhotoLibrary.Web", "Pages", "ForgotPasswordPage.razor"]),
            ("Go to login", ["src", "PhotoLibrary.Web", "Pages", "ForgotPasswordPage.razor"]),
            ("I have written the code down", ["src", "PhotoLibrary.UI", "Components", "RecoveryCodeBox.razor"]),
            ("Make a new recovery code", ["src", "PhotoLibrary.Web", "Pages", "Account", "PasswordPage.razor"]),
            ("Done", ["src", "PhotoLibrary.Server", "Maintenance", "AdminPasswordReset.cs"]),
        };

        foreach (var (text, file) in names)
        {
            Assert.Contains($"**{text}**", readme, StringComparison.Ordinal);
            Assert.True(RepoFiles.Read(file).Contains(text, StringComparison.Ordinal), $"\"{text}\" is not in {string.Join('/', file)}");
        }
    }

    [Fact]
    public void Readme_NoLongerSaysThereIsNoWayBack()
    {
        Assert.DoesNotContain("no way yet to get a lost admin password back", Readme(), StringComparison.Ordinal);
    }

    [Fact]
    public void Readme_SaysNothingElseIsChanged_LikeTheResetSays()
    {
        Assert.Contains("Photos, family accounts and settings were not changed.", RepoFiles.Read("src", "PhotoLibrary.Server", "Maintenance", "AdminPasswordReset.cs"));
        Assert.Contains("Your photos, the family accounts and the settings are never changed by them.", Readme(), StringComparison.Ordinal);
    }
}
