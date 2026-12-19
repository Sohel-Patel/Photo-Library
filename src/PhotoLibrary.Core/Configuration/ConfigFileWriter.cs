using System.Text.Json;
using System.Text.Json.Nodes;

namespace PhotoLibrary.Core.Configuration;

/// <summary>The config file cannot be read or written. The message says what to do.</summary>
public sealed class ConfigFileException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Writes the setup wizard's storage folder and the library id into the config file. This is the only place where the
/// app writes its own config file (the rule: the app writes only inside StorageRoot, plus its config file).
/// </summary>
public static class ConfigFileWriter
{
    public const string StorageRootKey = nameof(PhotoLibraryOptions.StorageRoot);
    public const string LibraryIdKey = nameof(PhotoLibraryOptions.LibraryId);

    // The config system also accepts comments and a comma after the last value, so we accept them too.
    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    /// <summary>
    /// Sets <c>StorageRoot</c> in <paramref name="configFile"/>. Every other setting in the file is kept
    /// (comments are lost). A missing file (and its folder) is created. A file that is not valid JSON is
    /// NOT overwritten: the admin may have typed settings into it.
    /// </summary>
    /// <exception cref="ConfigFileException">The file is broken, or the server may not write it.</exception>
    public static Task SetStorageRootAsync(string configFile, string storageRoot, CancellationToken cancellationToken) =>
        SetValuesAsync(configFile, [(StorageRootKey, storageRoot)], cancellationToken);

    /// <summary>
    /// Sets <c>StorageRoot</c> AND <c>LibraryId</c> in one write (the setup wizard), so the file never names a folder
    /// without its library id. Otherwise like <see cref="SetStorageRootAsync"/>.
    /// </summary>
    /// <exception cref="ConfigFileException">The file is broken, or the server may not write it.</exception>
    public static Task SetStorageAsync(string configFile, string storageRoot, string libraryId, CancellationToken cancellationToken) =>
        SetValuesAsync(configFile, [(StorageRootKey, storageRoot), (LibraryIdKey, libraryId)], cancellationToken);

    /// <summary>
    /// Sets only <c>LibraryId</c> (a library that had no id in the config yet: "Adopt" and "Upgrade old library" of
    /// task 4.2). Otherwise like <see cref="SetStorageRootAsync"/>.
    /// </summary>
    /// <exception cref="ConfigFileException">The file is broken, or the server may not write it.</exception>
    public static Task SetLibraryIdAsync(string configFile, string libraryId, CancellationToken cancellationToken) =>
        SetValuesAsync(configFile, [(LibraryIdKey, libraryId)], cancellationToken);

    private static async Task SetValuesAsync(
        string configFile, IReadOnlyList<(string Key, string Value)> values, CancellationToken cancellationToken)
    {
        try
        {
            var settings = await ReadAsync(configFile, cancellationToken);

            foreach (var (key, value) in values)
            {
                // Setting names are not case sensitive ("storageRoot" = "StorageRoot"). Remove every spelling,
                // or the file would have the setting twice and the server could not read it.
                foreach (var spelling in settings.Select(pair => pair.Key).Where(name => SameKey(name, key)).ToList())
                {
                    settings.Remove(spelling);
                }

                settings[key] = value;
            }

            var folder = Path.GetDirectoryName(Path.GetFullPath(configFile));
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            // Write a temp file first, then replace: a crash in the middle never leaves a half-written config.
            var tempFile = configFile + ".tmp";
            await File.WriteAllTextAsync(tempFile, settings.ToJsonString(WriteOptions), cancellationToken);
            File.Move(tempFile, configFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var settingNames = string.Join(" and ", values.Select(value => $"\"{value.Key}\""));
            throw new ConfigFileException(
                $"The server cannot write its config file '{configFile}': {ex.Message} " +
                $"Give the server permission to write it, or write {settingNames} into it yourself and restart the server.", ex);
        }
    }

    private static async Task<JsonObject> ReadAsync(string configFile, CancellationToken cancellationToken)
    {
        if (!File.Exists(configFile))
        {
            return [];
        }

        var text = await File.ReadAllTextAsync(configFile, cancellationToken);
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        try
        {
            return JsonNode.Parse(text, documentOptions: ReadOptions) as JsonObject
                ?? throw new ConfigFileException(NotValidMessage(configFile));
        }
        catch (JsonException ex)
        {
            throw new ConfigFileException(NotValidMessage(configFile), ex);
        }
    }

    private static bool SameKey(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string NotValidMessage(string configFile) =>
        $"The config file '{configFile}' is not valid JSON, so the server did not change it. Fix it or delete it, then try again.";
}
