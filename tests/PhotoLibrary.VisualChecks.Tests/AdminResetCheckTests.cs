using PhotoLibrary.VisualChecks.Checks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// Task 4.10d: check 4.10 runs the reset program on THIS PC, which can be the family's server. Without <c>--ConfigFile</c> the reset reads
/// the machine's real config file, so the check must always give its own temp one. These tests read the check's source.
/// </summary>
public class AdminResetCheckTests
{
    private static string Code() =>
        File.ReadAllText(Path.Combine(TempServer.FindRepoRoot(AppContext.BaseDirectory), "tools", "PhotoLibrary.VisualChecks", "Checks", "AdminResetCheck.cs"));

    [Fact]
    public void Check410_IsListed_AndNeedsNoLogin()
    {
        Assert.False(CheckList.All.Single(check => check.Name == "4.10").NeedsLogin);
        Assert.IsType<AdminResetCheck>(CheckList.All.Single(check => check.Name == "4.10"));
    }

    [Fact]
    public void TheReset_AlwaysGetsTheTempServersOwnConfigFile()
    {
        var code = Code();

        Assert.Contains("List<string> arguments = [\"reset-admin-password\", \"--ConfigFile\", server.ConfigFile];", code);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(code, "\"reset-admin-password\""));
    }

    [Fact]
    public void TheReset_GetsNoDevelopersOwnSettings()
    {
        var code = Code();

        Assert.Contains("StartsWith(\"PHOTOLIBRARY_\", StringComparison.OrdinalIgnoreCase)", code);
        Assert.Contains("start.Environment.Remove(name)", code);
    }

    [Fact]
    public void TheCheck_NeverAsksForAdministrator()
    {
        var code = Code();

        Assert.DoesNotContain("\"runas\"", code, StringComparison.OrdinalIgnoreCase); // no "Verb = \"runas\"" (the UAC prompt)
        Assert.DoesNotContain("Verb", code, StringComparison.Ordinal);
        Assert.Contains("start.UseShellExecute = false;", code); // the reset reads a pipe: it never starts a UAC prompt from there
    }
}

/// <summary>Task 4.10e: steps B12r and B13r of check 4.1 Part B (they need the other PC; these tests read the source).</summary>
public class InstalledResetEntryTests
{
    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine([TempServer.FindRepoRoot(AppContext.BaseDirectory), .. parts]));

    [Fact]
    public void TheStartMenuEntry_HasTheInstallersName()
    {
        var iss = Read("deploy", "windows", "PhotoLibrary.iss");

        Assert.Contains("#define ResetShortcutName \"Reset the admin password\"", iss);
        Assert.EndsWith(Path.Combine("PhotoLibrary", "Reset the admin password.lnk"), InstalledServiceCheck.ResetShortcut);
    }

    [Fact]
    public void PartB_ChecksTheEntryAfterTheUpgrade_AndItsRemovalAfterTheUninstall()
    {
        var code = Read("tools", "PhotoLibrary.VisualChecks", "Checks", "InstalledServiceCheck.cs");

        var upgrade = code.IndexOf("await UpgradeAsync();", StringComparison.Ordinal);
        var entry = code.IndexOf("await ResetEntryAsync();", StringComparison.Ordinal);
        var uninstall = code.IndexOf("await UninstallStepAsync();", StringComparison.Ordinal);
        var gone = code.IndexOf("ResetEntryGone();", StringComparison.Ordinal);
        Assert.True(upgrade < entry && entry < uninstall && uninstall < gone);
    }
}
