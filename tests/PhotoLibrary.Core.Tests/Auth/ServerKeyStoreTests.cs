using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using PhotoLibrary.Core.Auth;

namespace PhotoLibrary.Core.Tests.Auth;

/// <summary>Task 4.9b: the file with the server's key pair.</summary>
public sealed class ServerKeyStoreTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly string _keyFile;

    public ServerKeyStoreTests()
    {
        Directory.CreateDirectory(_folder.Path);
        _keyFile = Path.Combine(_folder.Path, "server-identity.key");
    }

    public void Dispose() => _folder.Dispose();

    private async Task<(byte[] PublicKey, PrivateFileRights Rights)> LoadAsync()
    {
        var loaded = await ServerKeyStore.LoadOrCreateAsync(_keyFile, CancellationToken.None);
        using var key = loaded.Key;
        return (key.ExportSubjectPublicKeyInfo(), loaded.Rights);
    }

    [Fact]
    public async Task Key_IsMadeOnce_AndKeptAfterARestart()
    {
        var first = await LoadAsync();
        var fileAfterFirst = await File.ReadAllBytesAsync(_keyFile);
        var second = await LoadAsync();

        Assert.Equal(first.PublicKey, second.PublicKey);
        Assert.Equal(fileAfterFirst, await File.ReadAllBytesAsync(_keyFile));
        Assert.Equal([_keyFile], Directory.GetFiles(_folder.Path)); // no temp file is left
    }

    [Fact]
    public async Task EveryLibrary_GetsItsOwnKey()
    {
        var first = await LoadAsync();
        File.Delete(_keyFile);

        Assert.NotEqual(first.PublicKey, (await LoadAsync()).PublicKey);
    }

    [Fact]
    public async Task TwoStartsAtTheSameMoment_EndWithOneKey()
    {
        var keys = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(LoadAsync)));

        Assert.All(keys, key => Assert.Equal(keys[0].PublicKey, key.PublicKey));
        Assert.Single(Directory.GetFiles(_folder.Path));
    }

    [Fact]
    public async Task KeyFile_LockedForAShortTime_IsStillLoaded()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // the short lock comes from how Windows renames a file
        }

        var before = await LoadAsync();

        Task<(byte[] PublicKey, PrivateFileRights Rights)> load;
        using (new FileStream(_keyFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            load = LoadAsync(); // the first try happens while the file is locked
            await Task.Delay(200);
        }

        var after = await load;
        Assert.Equal(before.PublicKey, after.PublicKey);
        Assert.Equal(PrivateFileRights.Private, after.Rights);
        AssertOnlyThisAccount(_keyFile);
    }

    [Fact]
    public async Task KeyFile_LockedTooLong_GivesTheError_AndIsNotChanged()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        await LoadAsync();
        var before = await File.ReadAllBytesAsync(_keyFile);

        using (new FileStream(_keyFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var error = await Assert.ThrowsAsync<IOException>(LoadAsync);
            Assert.Equal(unchecked((int)0x80070020), error.HResult); // Windows' own "used by another process"
        }

        Assert.Equal(before, await File.ReadAllBytesAsync(_keyFile));
        Assert.Equal([_keyFile], Directory.GetFiles(_folder.Path)); // no second key and no temp file
        AssertOnlyThisAccount(_keyFile);
    }

    [Fact]
    public async Task KeyFile_IsReadableOnlyByTheServerAccount()
    {
        var loaded = await LoadAsync();

        Assert.Equal(PrivateFileRights.Private, loaded.Rights); // right from the start, nothing had to be repaired
        AssertOnlyThisAccount(_keyFile);
    }

    [Fact]
    public void NewPrivateFile_HasItsRights_WhileItIsStillEmpty()
    {
        using (PrivateFile.Create(_keyFile))
        {
            AssertOnlyThisAccount(_keyFile);
        }
    }

    [Fact]
    public async Task KeyFile_WithTooManyRights_IsPutRight()
    {
        var before = await LoadAsync();
        LetEverybodyRead(_keyFile);
        Assert.False(PrivateFile.IsPrivate(_keyFile));

        var after = await LoadAsync();

        Assert.Equal(PrivateFileRights.PutRight, after.Rights);
        Assert.Equal(before.PublicKey, after.PublicKey); // the same key, only the rights changed
        AssertOnlyThisAccount(_keyFile);
    }

    [Fact]
    public async Task CopiedKeyFile_WithTheRightsOfItsFolder_IsPutRight()
    {
        // What a copy of the library gives: a normal file, with whatever rights the folder has.
        var before = await LoadAsync();
        var text = await File.ReadAllTextAsync(_keyFile);
        File.Delete(_keyFile);
        await File.WriteAllTextAsync(_keyFile, text);

        var after = await LoadAsync();

        Assert.Equal(PrivateFileRights.PutRight, after.Rights);
        Assert.Equal(before.PublicKey, after.PublicKey);
        AssertOnlyThisAccount(_keyFile);
    }

    [Theory]
    [InlineData("this is not a key !!!")]
    [InlineData("")]
    [InlineData("AAAA")]
    public async Task DamagedKeyFile_GivesAClearError_AndIsNotReplaced(string content)
    {
        await File.WriteAllTextAsync(_keyFile, content);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(LoadAsync);

        Assert.Contains("damaged", error.Message);
        Assert.Equal(content, await File.ReadAllTextAsync(_keyFile));
    }

    [Fact]
    public async Task AKeyOfAnotherKind_IsRefused()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        await File.WriteAllTextAsync(_keyFile, Convert.ToBase64String(other.ExportPkcs8PrivateKey()));

        await Assert.ThrowsAsync<InvalidOperationException>(LoadAsync);
    }

    // Asks the system itself, not PrivateFile.IsPrivate, so a mistake there cannot hide.
    private static void AssertOnlyThisAccount(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            return;
        }

        using var me = WindowsIdentity.GetCurrent();
        var security = new FileInfo(path).GetAccessControl();
        var rule = Assert.Single(security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());
        Assert.Equal(me.User, rule.IdentityReference);
        Assert.Equal(me.User, security.GetOwner(typeof(SecurityIdentifier)));
        Assert.True(security.AreAccessRulesProtected); // nothing comes from the folder
    }

    private static void LetEverybodyRead(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            return;
        }

        var file = new FileInfo(path);
        var security = file.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.Read, AccessControlType.Allow));
        file.SetAccessControl(security);
    }
}
