using System.Text.Json.Nodes;
using PhotoLibrary.Core.Configuration;

namespace PhotoLibrary.Core.Tests.Configuration;

public class ConfigFileWriterTests
{
    private static readonly string Photos = Path.Combine(Path.GetTempPath(), "Photos");

    [Fact]
    public async Task NoConfigFile_IsCreatedWithStorageRoot()
    {
        using var temp = new TempFolder();
        var configFile = Path.Combine(temp.Path, "sub", "config.json"); // the folder does not exist yet

        await ConfigFileWriter.SetStorageRootAsync(configFile, Photos, CancellationToken.None);

        var json = JsonNode.Parse(await File.ReadAllTextAsync(configFile))!;
        Assert.Equal(Photos, (string?)json["StorageRoot"]);
        Assert.False(File.Exists(configFile + ".tmp")); // the temp file was renamed, not left behind
    }

    [Fact]
    public async Task OtherSettings_AreKept()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(temp.Path);
        var configFile = Path.Combine(temp.Path, "config.json");
        await File.WriteAllTextAsync(configFile, """
            {
              // written by the admin
              "storageRoot": "",
              "Port": 5091,
              "Auth": { "AccessTokenMinutes": 1 },
            }
            """);

        await ConfigFileWriter.SetStorageRootAsync(configFile, Photos, CancellationToken.None);

        var json = JsonNode.Parse(await File.ReadAllTextAsync(configFile))!.AsObject();
        Assert.Equal(Photos, (string?)json["StorageRoot"]);
        Assert.False(json.ContainsKey("storageRoot")); // the old spelling is gone: never two StorageRoot settings
        Assert.Equal(5091, (int)json["Port"]!);
        Assert.Equal(1, (int)json["Auth"]!["AccessTokenMinutes"]!);
    }

    [Fact]
    public async Task BrokenConfigFile_IsNotOverwritten()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(temp.Path);
        var configFile = Path.Combine(temp.Path, "config.json");
        const string broken = "{ \"Port\": 5091, ";
        await File.WriteAllTextAsync(configFile, broken);

        var error = await Assert.ThrowsAsync<ConfigFileException>(() =>
            ConfigFileWriter.SetStorageRootAsync(configFile, Photos, CancellationToken.None));

        Assert.Contains("not valid JSON", error.Message);
        Assert.Equal(broken, await File.ReadAllTextAsync(configFile));
    }

    [Fact]
    public async Task ConfigFileThatCannotBeWritten_GivesAClearError()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(Path.GetDirectoryName(temp.Path)!);
        await File.WriteAllTextAsync(temp.Path, "a file where the config folder should be");
        var configFile = Path.Combine(temp.Path, "config.json");

        var error = await Assert.ThrowsAsync<ConfigFileException>(() =>
            ConfigFileWriter.SetStorageRootAsync(configFile, Photos, CancellationToken.None));

        Assert.Contains("cannot write its config file", error.Message);
    }

    private const string LibraryId = "0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task StorageRootAndLibraryId_AreWrittenTogether()
    {
        using var temp = new TempFolder();
        var configFile = Path.Combine(temp.Path, "config.json");

        await ConfigFileWriter.SetStorageAsync(configFile, Photos, LibraryId, CancellationToken.None);

        var json = JsonNode.Parse(await File.ReadAllTextAsync(configFile))!;
        Assert.Equal(Photos, (string?)json["StorageRoot"]);
        Assert.Equal(LibraryId, (string?)json["LibraryId"]);
    }

    [Fact]
    public async Task LibraryIdAlone_KeepsStorageRootAndReplacesEverySpellingOfTheOldId()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(temp.Path);
        var configFile = Path.Combine(temp.Path, "config.json");
        await File.WriteAllTextAsync(configFile, $$"""{ "StorageRoot": "{{Photos.Replace(@"\", @"\\")}}", "libraryid": "", "Port": 5091 }""");

        await ConfigFileWriter.SetLibraryIdAsync(configFile, LibraryId, CancellationToken.None);

        var json = JsonNode.Parse(await File.ReadAllTextAsync(configFile))!.AsObject();
        Assert.Equal(LibraryId, (string?)json["LibraryId"]);
        Assert.False(json.ContainsKey("libraryid")); // never two LibraryId settings
        Assert.Equal(Photos, (string?)json["StorageRoot"]);
        Assert.Equal(5091, (int)json["Port"]!);
    }

    [Fact]
    public async Task LibraryId_IsNotWrittenIntoABrokenConfigFile()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(temp.Path);
        var configFile = Path.Combine(temp.Path, "config.json");
        const string broken = "{ \"Port\": 5091, ";
        await File.WriteAllTextAsync(configFile, broken);

        await Assert.ThrowsAsync<ConfigFileException>(() =>
            ConfigFileWriter.SetLibraryIdAsync(configFile, LibraryId, CancellationToken.None));

        Assert.Equal(broken, await File.ReadAllTextAsync(configFile));
    }
}