using Microsoft.Data.Sqlite;
using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Data;

public static class DatabaseConnection
{
    /// <summary>
    /// The SQLite connection string for the database file inside the storage root
    /// (<c>StorageRoot/data/library.db</c>). The path always comes from <see cref="StorageLayout"/>.
    /// </summary>
    public static string Build(StorageLayout layout) =>
        new SqliteConnectionStringBuilder { DataSource = layout.DatabaseFile }.ToString();
}
