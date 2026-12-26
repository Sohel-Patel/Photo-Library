using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace PhotoLibrary.Core.Auth;

/// <summary>Who may use a <see cref="PrivateFile"/>, after the check at start.</summary>
public enum PrivateFileRights
{
    /// <summary>Only the account that runs the server.</summary>
    Private,

    /// <summary>Other accounts had rights too. They were taken away now.</summary>
    PutRight,

    /// <summary>Other accounts may have rights and this cannot be changed (for example a disk without file rights, such as exFAT).</summary>
    NotPrivate,
}

/// <summary>
/// A file that only the account running the server may use. On Windows: no inherited rights and one entry, this account
/// (<c>NT SERVICE\PhotoLibrary</c> when installed). On Linux: mode 0600.
/// </summary>
public static class PrivateFile
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>
    /// Makes a new file that has its final rights from the first moment: it is never open to others, not even while it is empty.
    /// Fails when the file exists.
    /// </summary>
    public static FileStream Create(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileInfo(path).Create(
                FileMode.CreateNew, FileSystemRights.Write, FileShare.None, bufferSize: 4096, FileOptions.None, OnlyThisAccount());
        }

        return new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            UnixCreateMode = OwnerOnly,
        });
    }

    /// <summary>Checks the rights of an existing file and puts them right when they are too wide.</summary>
    public static PrivateFileRights CheckAndPutRight(string path)
    {
        try
        {
            if (IsPrivate(path))
            {
                return PrivateFileRights.Private;
            }

            if (OperatingSystem.IsWindows())
            {
                new FileInfo(path).SetAccessControl(OnlyThisAccount());
            }
            else
            {
                File.SetUnixFileMode(path, OwnerOnly);
            }

            // Look again: some disks take the change without an error and then do not keep it.
            return IsPrivate(path) ? PrivateFileRights.PutRight : PrivateFileRights.NotPrivate;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            return PrivateFileRights.NotPrivate;
        }
    }

    /// <summary>True when only the account that runs this process has rights on the file.</summary>
    public static bool IsPrivate(string path) =>
        OperatingSystem.IsWindows() ? IsPrivateOnWindows(path) : (File.GetUnixFileMode(path) & ~OwnerOnly) == 0;

    [SupportedOSPlatform("windows")]
    private static bool IsPrivateOnWindows(string path)
    {
        var me = ThisAccount();
        var security = new FileInfo(path).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);

        // The owner counts too: the owner of a file can always give himself rights.
        if (!security.AreAccessRulesProtected || !me.Equals(security.GetOwner(typeof(SecurityIdentifier))))
        {
            return false;
        }

        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
        foreach (FileSystemAccessRule rule in rules)
        {
            if (!me.Equals(rule.IdentityReference))
            {
                return false;
            }
        }

        return rules.Count > 0; // no list at all would mean "everybody"
    }

    [SupportedOSPlatform("windows")]
    private static FileSecurity OnlyThisAccount()
    {
        var me = ThisAccount();
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(me);
        security.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, AccessControlType.Allow));
        return security;
    }

    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier ThisAccount()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User ?? throw new InvalidOperationException("Windows does not say which account runs the server.");
    }
}
