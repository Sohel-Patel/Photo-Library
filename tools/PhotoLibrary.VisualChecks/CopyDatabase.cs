using System.Globalization;
using Microsoft.Data.Sqlite;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// Reads and changes the database of a <see cref="StorageCopy"/> with plain SQL (never the dev database: a copy only).
/// A check uses it to set up a situation BEFORE the copy's server starts, and to look at the result while the server runs
/// (a read-only connection is fine next to the server: the database is in WAL mode).
/// </summary>
public static class CopyDatabase
{
    private static SqliteConnection Open(StorageCopy copy, bool write) =>
        new(new SqliteConnectionStringBuilder
        {
            DataSource = copy.DatabaseFile,
            Mode = write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,
            Pooling = false, // let go of the file when closed: the copy is deleted later
        }.ToString());

    /// <summary>The first value of the first row, as a number (0 when there is no row).</summary>
    public static long Scalar(StorageCopy copy, string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = Open(copy, write: false);
        connection.Open();
        using var command = Command(connection, sql, parameters);
        return Convert.ToInt64(command.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);
    }

    /// <summary>The first value of the first row, as text (null when there is no row or the value is NULL).</summary>
    public static string? Text(StorageCopy copy, string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = Open(copy, write: false);
        connection.Open();
        using var command = Command(connection, sql, parameters);
        return command.ExecuteScalar() is { } value and not DBNull ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>Changes rows. Returns how many.</summary>
    public static int Execute(StorageCopy copy, string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = Open(copy, write: true);
        connection.Open();
        using var command = Command(connection, sql, parameters);
        return command.ExecuteNonQuery();
    }

    /// <summary>Reads every row with <paramref name="read"/>.</summary>
    public static List<T> Query<T>(StorageCopy copy, string sql, Func<SqliteDataReader, T> read)
    {
        using var connection = Open(copy, write: false);
        connection.Open();
        using var command = Command(connection, sql, []);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(read(reader));
        }

        return rows;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, (string Name, object Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }
}
