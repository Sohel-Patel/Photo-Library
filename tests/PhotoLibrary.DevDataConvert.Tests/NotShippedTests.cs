using PhotoLibrary.DevDataConvert;
using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.DevDataConvert.Tests;

public sealed class NotShippedTests
{
    private static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PhotoLibrary.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("PhotoLibrary.slnx not found");
    }

    [Fact]
    public void DevDataConvert_IsNotShipped()
    {
        // The release script, the publish script, the installer and the Android project must never name the tool.
        var files = Directory.GetFiles(Path.Combine(Root(), "deploy"), "*", SearchOption.AllDirectories)
            .Where(file => Path.GetExtension(file) is ".ps1" or ".iss" or ".md" or ".txt")
            .Append(Path.Combine(Root(), "src", "PhotoLibrary.Server", "PhotoLibrary.Server.csproj"))
            .Append(Path.Combine(Root(), "src", "PhotoLibrary.Mobile", "PhotoLibrary.Mobile.csproj"))
            .ToList();

        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            Assert.DoesNotContain("DevDataConvert", File.ReadAllText(file), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void NoShippedProject_ReferencesTheConversionTool()
    {
        var projects = Directory.GetFiles(Path.Combine(Root(), "src"), "*.csproj", SearchOption.AllDirectories);

        Assert.NotEmpty(projects);
        foreach (var project in projects)
        {
            Assert.DoesNotContain("DevDataConvert", File.ReadAllText(project), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void TheDefaultDevAdminName_IsTheSameInBothTools_AndNotTheDevUsersName()
    {
        Assert.Equal(DevAdminDefaults.AdminUserName, DevCredentials.DefaultAdminUserName);
        Assert.NotEqual("devadmin", DevCredentials.DefaultAdminUserName); // "devadmin" is the dev MEMBER (it owns the photos)
    }
}
