using System.Text.RegularExpressions;

namespace PhotoLibrary.Mobile.Tests;

/// <summary>
/// Task 3.9a: the Release key. The key file and its password must never be in the repo: the project reads them from the owner's environment
/// variables. These tests read the project file as text (no phone, no key needed).
/// </summary>
public class ReleaseSigningTests
{
    private static string Project() => MobileProjectFiles.Read("PhotoLibrary.Mobile.csproj");

    [Fact]
    public void TheProject_NamesNoKeyFile()
    {
        var project = Project();

        Assert.DoesNotContain(".keystore", project.Replace("PL_ANDROID_KEYSTORE", ""), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".jks", project, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".pfx", project, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"[A-Za-z]:\\", project); // no drive path at all (the key file comes from the variable)
    }

    [Fact]
    public void ThePassword_IsReadByTheSigningToolFromTheEnvironment_NeverWrittenInTheProject()
    {
        var project = Project();

        Assert.Contains("<AndroidSigningStorePass>env:PL_ANDROID_KEYSTORE_PASSWORD</AndroidSigningStorePass>", project);
        Assert.Contains("<AndroidSigningKeyPass>env:PL_ANDROID_KEYSTORE_PASSWORD</AndroidSigningKeyPass>", project);
        // The value of the variable is never copied into a property: it may only appear inside a Condition ("is it empty?").
        Assert.DoesNotMatch(@">\s*\$\(PL_ANDROID_KEYSTORE_PASSWORD\)\s*<", project);
        Assert.DoesNotMatch(@"Text=""[^""]*\$\(PL_ANDROID_KEYSTORE_PASSWORD\)", project);
    }

    [Fact]
    public void TheReleaseKey_IsUsedOnlyForReleaseBuilds_AndOnlyWhenTheVariableIsSet()
    {
        var project = Project();

        Assert.Matches(@"<PropertyGroup Condition=""'\$\(Configuration\)' == 'Release' And '\$\(PL_ANDROID_KEYSTORE\)' != ''"">\s*<AndroidKeyStore>true</AndroidKeyStore>", project);
        Assert.Contains("<AndroidSigningKeyStore>$(PL_ANDROID_KEYSTORE)</AndroidSigningKeyStore>", project);
    }

    [Fact]
    public void AHalfSetKey_FailsTheBuild_InsteadOfSilentlyUsingTheDebugKey()
    {
        var project = Project();

        Assert.Contains("!Exists('$(PL_ANDROID_KEYSTORE)')", project);
        Assert.Contains("'$(PL_ANDROID_KEYSTORE_PASSWORD)' == ''", project);
        Assert.Equal(2, Regex.Matches(project, "<Error ").Count);
    }

    [Fact]
    public void GitIgnore_HasTheKeyFileTypes_AsASafetyNet()
    {
        var lines = File.ReadAllLines(Path.Combine(MobileProjectFiles.Folder, "..", "..", ".gitignore")).Select(line => line.Trim()).ToList();

        Assert.Contains("*.keystore", lines);
        Assert.Contains("*.jks", lines);
    }
}
