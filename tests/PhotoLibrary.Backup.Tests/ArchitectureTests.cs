using System.Reflection;

namespace PhotoLibrary.Backup.Tests;

public class ArchitectureTests
{
    [Fact]
    public void BackupProject_DoesNotUseAndroid_Maui_AspNetCore_OrEntityFramework()
    {
        var backup = Assembly.Load("PhotoLibrary.Backup");

        var forbidden = backup.GetReferencedAssemblies()
            .Select(a => a.Name ?? "")
            .Where(name => name.StartsWith("Microsoft.Maui", StringComparison.Ordinal)
                        || name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
                        || name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
                        || name.StartsWith("Mono.Android", StringComparison.Ordinal)
                        || name.StartsWith("Xamarin", StringComparison.Ordinal)
                        || name is "PhotoLibrary.Core" or "PhotoLibrary.Data" or "PhotoLibrary.Server" or "PhotoLibrary.UI" or "PhotoLibrary.Mobile")
            .ToList();

        Assert.Empty(forbidden);
    }
}
