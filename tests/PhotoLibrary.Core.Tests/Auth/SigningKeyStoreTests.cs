using PhotoLibrary.Core.Auth;

namespace PhotoLibrary.Core.Tests.Auth;

public class SigningKeyStoreTests
{
    [Fact]
    public async Task First_run_creates_a_new_key_file()
    {
        using var folder = new TempFolder();
        Directory.CreateDirectory(folder.Path);
        var keyFile = Path.Combine(folder.Path, "jwt-signing.key");

        var key = await SigningKeyStore.LoadOrCreateAsync(keyFile, CancellationToken.None);

        Assert.True(File.Exists(keyFile));
        Assert.Equal(SigningKeyStore.KeySizeBytes, key.Length);
        Assert.False(File.Exists(keyFile + ".tmp")); // the temp file is gone
    }

    [Fact]
    public async Task Next_run_loads_the_same_key()
    {
        using var folder = new TempFolder();
        Directory.CreateDirectory(folder.Path);
        var keyFile = Path.Combine(folder.Path, "jwt-signing.key");

        var first = await SigningKeyStore.LoadOrCreateAsync(keyFile, CancellationToken.None);
        var second = await SigningKeyStore.LoadOrCreateAsync(keyFile, CancellationToken.None);

        Assert.Equal(first, second);
    }

    [Fact]
    public async Task Every_install_gets_a_different_key()
    {
        using var folderA = new TempFolder();
        using var folderB = new TempFolder();
        Directory.CreateDirectory(folderA.Path);
        Directory.CreateDirectory(folderB.Path);

        var keyA = await SigningKeyStore.LoadOrCreateAsync(Path.Combine(folderA.Path, "k"), CancellationToken.None);
        var keyB = await SigningKeyStore.LoadOrCreateAsync(Path.Combine(folderB.Path, "k"), CancellationToken.None);

        Assert.NotEqual(keyA, keyB);
    }

    [Fact]
    public async Task Damaged_key_file_gives_a_clear_error()
    {
        using var folder = new TempFolder();
        Directory.CreateDirectory(folder.Path);
        var keyFile = Path.Combine(folder.Path, "jwt-signing.key");
        await File.WriteAllTextAsync(keyFile, "this is not base64 !!!");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => SigningKeyStore.LoadOrCreateAsync(keyFile, CancellationToken.None));

        Assert.Contains("damaged", error.Message);
    }

    [Fact]
    public async Task Too_short_key_gives_a_clear_error()
    {
        using var folder = new TempFolder();
        Directory.CreateDirectory(folder.Path);
        var keyFile = Path.Combine(folder.Path, "jwt-signing.key");
        await File.WriteAllTextAsync(keyFile, Convert.ToBase64String(new byte[16]));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => SigningKeyStore.LoadOrCreateAsync(keyFile, CancellationToken.None));

        Assert.Contains("too short", error.Message);
    }

    [Fact]
    public async Task On_Linux_and_Mac_only_the_owner_can_read_the_key_file()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Windows has no Unix file modes; this check runs on Linux (Docker, Raspberry Pi)
        }

        using var folder = new TempFolder();
        Directory.CreateDirectory(folder.Path);
        var keyFile = Path.Combine(folder.Path, "jwt-signing.key");

        await SigningKeyStore.LoadOrCreateAsync(keyFile, CancellationToken.None);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(keyFile));
    }
}
