using System.Text.RegularExpressions;
using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// The owner's rules (CLAUDE.md): everything this project creates lives inside the repository (data, logs, screenshots and temp copies in
/// the git-ignored <c>.local</c> folder), and the repository works on any PC. So the program code, the check tool and the scripts
/// (<c>src</c>, <c>tools</c>, <c>deploy</c>) and the working instructions never name a fixed drive: a place outside the repository comes
/// from a variable (ANDROID_HOME, ANDROID_AVD_HOME, JAVA_HOME, PL_ANDROID_KEYSTORE, %ProgramData%, %ProgramFiles%). Comments are not
/// read (they may name a place as an example). The unit tests themselves may use %TEMP% (only the user-folder rule is checked there).
/// </summary>
public sealed partial class NoPathsOutsideTheRepoTests
{
    /// <summary>The files a person or Claude Code follows on either PC. The records in docs/tasks and docs/plan.md are not checked.</summary>
    private static readonly string[] Instructions = ["CLAUDE.md", "docs/developer-guide.md", "docs/codebase-map.md"];

    /// <summary>
    /// Text that looks like a path but only SHOWS an example to the person in the setup wizard (the server never creates it by itself:
    /// the person types the folder).
    /// </summary>
    private static readonly string[] ExampleTexts = [@"D:\PhotoLibrary."];

    /// <summary>Windows folders of the user that the code must never use (%TEMP% is only for the unit tests).</summary>
    private static readonly string[] ForbiddenInCode =
    [
        "Path.GetTempPath(", "Path.GetTempFileName(", "SpecialFolder.MyPictures", "SpecialFolder.MyDocuments", "SpecialFolder.Personal",
        "SpecialFolder.Desktop", "SpecialFolder.UserProfile", "SpecialFolder.LocalApplicationData", "SpecialFolder.ApplicationData",
        "$env:TEMP", "$env:TMP", "$env:USERPROFILE", "$env:APPDATA", "%TEMP%", "%TMP%", "%USERPROFILE%", "%APPDATA%", "%LOCALAPPDATA%",
    ];

    /// <summary>User folders that not even the unit tests may use (they belong to the owner).</summary>
    private static readonly string[] ForbiddenInTests =
    [
        "SpecialFolder.MyPictures", "SpecialFolder.MyDocuments", "SpecialFolder.Personal", "SpecialFolder.Desktop", "SpecialFolder.UserProfile",
    ];

    private static readonly string[] CodeFileTypes = [".cs", ".razor", ".ps1", ".psm1", ".iss", ".cmd", ".bat", ".sh", ".csproj", ".props", ".targets", ".json"];

    private static string Repo => TempServer.FindRepoRoot(AppContext.BaseDirectory, otherCheckout: null);

    [Fact]
    public void TheCode_NamesNoFixedDriveFolder()
    {
        var found = CodeLines(["src", "tools", "deploy"])
            .SelectMany(line => DrivePath().Matches(line.Text).Select(match => (line.Where, Path: match.Value)))
            .Where(hit => !IsExampleText(hit.Path))
            .Select(hit => $"{hit.Where}: {hit.Path}")
            .ToList();

        Assert.True(found.Count == 0, "Hard-coded drive paths (use a variable or a path inside the repository):\n" + string.Join("\n", found));
    }

    [Fact]
    public void TheInstructions_NameNoFixedDrive_SoTheyWorkOnEveryPc()
    {
        var found = Instructions
            .SelectMany(file => File.ReadLines(Path.Combine(Repo, file)).Select((text, index) => (Where: $"{file}:{index + 1}", Text: text)))
            .SelectMany(line => DrivePath().Matches(line.Text).Select(match => $"{line.Where}: {match.Value}"))
            .ToList();

        Assert.True(found.Count == 0, "An instruction names a fixed drive:\n" + string.Join("\n", found));
    }

    [Fact]
    public void TheCode_NeverUsesTheTempFolderOrTheUsersOwnFolders()
    {
        var found = CodeLines(["src", "tools", "deploy"])
            .SelectMany(line => ForbiddenInCode.Where(word => line.Text.Contains(word, StringComparison.OrdinalIgnoreCase))
                .Where(word => !IsTheInnoSetupProgramFolder(line.Text, word))
                .Select(word => $"{line.Where}: {word}"))
            .ToList();

        Assert.True(found.Count == 0, "The code uses a folder outside the repository:\n" + string.Join("\n", found));
    }

    [Fact]
    public void TheTests_NeverUseTheUsersPicturesDocumentsDesktopOrProfileFolder()
    {
        var found = CodeLines(["tests"])
            .Where(line => !line.Where.Contains(nameof(NoPathsOutsideTheRepoTests), StringComparison.Ordinal)) // this file lists the words
            .SelectMany(line => ForbiddenInTests.Where(word => line.Text.Contains(word, StringComparison.Ordinal)).Select(word => $"{line.Where}: {word}"))
            .ToList();

        Assert.True(found.Count == 0, "A test uses one of the owner's folders:\n" + string.Join("\n", found));
    }

    [Fact]
    public void TheScan_FindsAHardCodedPath_AndLetsTheAllowedOnesAndCommentsPass()
    {
        foreach (var fixedDrive in new[] { @"D:\Android\sdk", @"F:\Workspace\Android", @"C:\Users\someone\.android", @"C:\ProgramData\PhotoLibrary" })
        {
            Assert.Matches(DrivePath(), fixedDrive);
        }

        foreach (var variable in new[]
        {
            @"%ANDROID_HOME%\platform-tools", @"$env:ANDROID_AVD_HOME\x.avd", @"$(PL_ANDROID_KEYSTORE)", @"%JAVA_HOME%\bin",
            @"%ProgramData%\PhotoLibrary\config.json", @"%ProgramFiles%\PhotoLibrary", @"<repo>\.local\shots",
        })
        {
            Assert.DoesNotMatch(DrivePath(), variable);
        }

        Assert.True(IsExampleText(@"D:\PhotoLibrary."));
        Assert.False(IsExampleText(@"D:\PhotoLibraryHome"));

        Assert.Equal(@"D:\TestPhotos", DrivePath().Match(@"var x = @""D:\TestPhotos"";").Value);
        Assert.Equal(@"C:\Temp\x", DrivePath().Match(@"var x = ""C:\\Temp\\x"";").Value.Replace(@"\\", @"\", StringComparison.Ordinal));
        Assert.Equal("", WithoutComment(@"/// for example D:\TestPhotos", ".cs"));
        Assert.Equal("var a = 1;", WithoutComment(@"var a = 1; // D:\TestPhotos", ".cs").Trim());
        Assert.Equal(@"var u = ""http://x"";", WithoutComment(@"var u = ""http://x"";", ".cs"));
        Assert.Equal("", WithoutComment(@"# D:\TestPhotos", ".ps1"));
        Assert.Equal("", WithoutComment(@"; D:\TestPhotos", ".iss"));
    }

    private static bool IsExampleText(string path)
    {
        var plain = path.Replace(@"\\", @"\", StringComparison.Ordinal);
        return ExampleTexts.Any(example => plain.Equals(example, StringComparison.OrdinalIgnoreCase)
            || plain.Equals(example.TrimEnd('.'), StringComparison.OrdinalIgnoreCase));
    }

    // The installer build looks for Inno Setup in its normal per-user program folder (allowed: a normal install folder).
    private static bool IsTheInnoSetupProgramFolder(string line, string word) =>
        word.Equals("$env:LOCALAPPDATA", StringComparison.OrdinalIgnoreCase) && line.Contains("Inno Setup", StringComparison.Ordinal);

    private static IEnumerable<(string Where, string Text)> CodeLines(string[] topFolders)
    {
        foreach (var top in topFolders.Select(folder => Path.Combine(Repo, folder)).Where(Directory.Exists))
        {
            foreach (var file in Directory.EnumerateFiles(top, "*", SearchOption.AllDirectories).Where(IsCodeFile))
            {
                var type = Path.GetExtension(file).ToLowerInvariant();
                var number = 0;
                foreach (var line in File.ReadLines(file))
                {
                    number++;
                    var code = WithoutComment(line, type);
                    if (code.Length > 0)
                    {
                        yield return ($"{Path.GetRelativePath(Repo, file)}:{number}", code);
                    }
                }
            }
        }
    }

    private static bool IsCodeFile(string file)
    {
        var parts = Path.GetRelativePath(Repo, file).Split(Path.DirectorySeparatorChar);
        return CodeFileTypes.Contains(Path.GetExtension(file).ToLowerInvariant())
            && !parts.Any(part => part is "bin" or "obj" or "node_modules" or "lib" or ".local");
    }

    /// <summary>The line without its comment (a whole comment line becomes empty). Crude on purpose: a "//" after a space starts a comment.</summary>
    private static string WithoutComment(string line, string type)
    {
        var trimmed = line.TrimStart();
        switch (type)
        {
            case ".ps1" or ".psm1" or ".sh":
                return trimmed.StartsWith('#') ? "" : line;
            case ".iss":
                return trimmed.StartsWith(';') ? "" : line;
            case ".cmd" or ".bat":
                return trimmed.StartsWith("rem ", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("::", StringComparison.Ordinal) ? "" : line;
            case ".csproj" or ".props" or ".targets" or ".json":
                return trimmed.StartsWith("<!--", StringComparison.Ordinal) ? "" : line;
            default:
                if (trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith("/*", StringComparison.Ordinal)
                    || trimmed.StartsWith('*') || trimmed.StartsWith("@*", StringComparison.Ordinal) || trimmed.StartsWith("<!--", StringComparison.Ordinal))
                {
                    return "";
                }

                var comment = TrailingComment().Match(line);
                return comment.Success ? line[..comment.Index] : line;
        }
    }

    // A Windows drive path: a letter, a colon, one or two backslashes, then folder names without spaces ("Program Files" is the one name with
    // a space); a regex like \s or \d is not a path (one letter only).
    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Za-z]:\\{1,2}(Program Files( \(x86\))?|[A-Za-z][A-Za-z0-9_.$-]+)(\\{1,2}[A-Za-z0-9_.$-]+)*")]
    private static partial Regex DrivePath();

    [GeneratedRegex(@"\s//")]
    private static partial Regex TrailingComment();
}
