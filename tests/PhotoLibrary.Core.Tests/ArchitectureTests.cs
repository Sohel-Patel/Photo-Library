using System.Reflection;

namespace PhotoLibrary.Core.Tests;

public class ArchitectureTests
{
    [Fact]
    public void Core_does_not_reference_AspNetCore_or_EntityFrameworkCore()
    {
        var core = Assembly.Load("PhotoLibrary.Core");

        var forbidden = core.GetReferencedAssemblies()
            .Select(a => a.Name ?? "")
            .Where(name => name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
                        || name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal))
            .ToList();

        Assert.Empty(forbidden);
    }
}
