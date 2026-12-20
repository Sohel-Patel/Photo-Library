using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Core.Accounts;

/// <summary>Why a name for a new family account was refused. The words are in <see cref="MemberNameRules.MessageFor"/>.</summary>
public enum MemberNameProblem
{
    /// <summary>Empty after trimming, or shorter than <see cref="MemberNameRules.MinLength"/>.</summary>
    TooShort,

    TooLong,

    /// <summary>A character other than a letter a to z, a digit, a space, ".", "-" or "_", or no letter or digit at all.</summary>
    BadCharacters,

    /// <summary>The name of the admin account (the admin has no library, so nobody else may look like it).</summary>
    AdminName,

    /// <summary>Another account has this name (upper and lower case do not count as different).</summary>
    Taken,

    /// <summary>Another account has a different name but the SAME library folder ("Anna B" and "anna_b").</summary>
    SameFolder,
}

/// <summary>
/// The rules for the name of a new family account (docs/tasks/4.6-phase-4c-overview.md, rule 10). Plain C#, no ASP.NET Core.
/// The library folder of a person is named after the name (<see cref="SafeName.ToFolderName"/>), and two accounts must never
/// share a folder, so the folder name is checked too. A name cannot be changed later.
/// </summary>
public static class MemberNameRules
{
    public const int MinLength = 3;
    public const int MaxLength = 32;

    /// <summary>Null when the name is fine; else the first rule it breaks.</summary>
    /// <param name="name">The name as typed (it is trimmed here).</param>
    /// <param name="adminName">The name of the admin account.</param>
    /// <param name="existingNames">The names of ALL accounts that exist now, the admin's too.</param>
    public static MemberNameProblem? Check(string? name, string adminName, IEnumerable<string> existingNames)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length < MinLength)
        {
            return MemberNameProblem.TooShort;
        }

        if (trimmed.Length > MaxLength)
        {
            return MemberNameProblem.TooLong;
        }

        if (!trimmed.All(IsAllowed) || !trimmed.Any(char.IsAsciiLetterOrDigit))
        {
            return MemberNameProblem.BadCharacters;
        }

        if (string.Equals(trimmed, adminName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return MemberNameProblem.AdminName;
        }

        var others = existingNames.ToList();
        if (others.Any(other => string.Equals(other.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            return MemberNameProblem.Taken;
        }

        var folder = SafeName.ToFolderName(trimmed);
        if (others.Any(other => FolderOrNull(other) == folder))
        {
            return MemberNameProblem.SameFolder;
        }

        return null;
    }

    /// <summary>The words shown to the person (and sent in the answer of the server).</summary>
    public static string MessageFor(MemberNameProblem problem) => problem switch
    {
        MemberNameProblem.TooShort => $"The name must have at least {MinLength} characters.",
        MemberNameProblem.TooLong => $"The name can have at most {MaxLength} characters.",
        MemberNameProblem.BadCharacters => "Use only the letters a to z, digits, spaces, dots, dashes and underscores in the name.",
        MemberNameProblem.AdminName => "This name cannot be used. Choose another name.",
        MemberNameProblem.Taken => "This name is already taken. Choose another name.",
        _ => "This name is too close to the name of another account. Choose another name.",
    };

    /// <summary>
    /// The letters a to z (any case), digits, space, ".", "-" and "_". Only these, because the library folder is made
    /// from the name and <see cref="SafeName.ToFolderName"/> turns every other character into "_": two names with letters
    /// like "ä" or "李" would end up in the SAME folder.
    /// </summary>
    private static bool IsAllowed(char c) => char.IsAsciiLetterOrDigit(c) || c is ' ' or '.' or '-' or '_';

    /// <summary>The folder of an existing account, or null when its name cannot make one (such an account has no folder to clash with).</summary>
    private static string? FolderOrNull(string existingName)
    {
        try
        {
            return SafeName.ToFolderName(existingName);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
