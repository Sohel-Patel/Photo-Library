using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace PhotoLibrary.Data;

/// <summary>
/// Used only by the <c>dotnet ef</c> tool when creating migrations, so it does not need
/// the server's config. Creating a migration never opens this database file.
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<PhotoLibraryDbContext>
{
    public PhotoLibraryDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PhotoLibraryDbContext>()
            .UseSqlite("Data Source=design-time.db")
            .Options);
}
