namespace PhotoLibrary.VisualChecks;

/// <summary>
/// The dev login, read from the environment variables PL_DEV_USER and PL_DEV_PASSWORD. Since task 4.6c there are TWO dev accounts
/// with clear, separate names (docs/developer-guide.md, "The dev accounts"):
/// <list type="bullet">
/// <item>the dev MEMBER (<see cref="UserName"/>, PL_DEV_USER): owns the photos of the dev library and of every check library, logs the web page and the phone in;</item>
/// <item>the dev ADMIN (<see cref="Admin"/>, PL_DEV_ADMIN_USER, default <see cref="DefaultAdminUserName"/>): runs the dev server, owns no photos, only for <c>admin/...</c> calls. It has the same password.</item>
/// </list>
/// It is never printed: <see cref="ToString"/> hides both values, and error messages only name the variables.
/// </summary>
public sealed class DevCredentials
{
    public const string UserVariable = "PL_DEV_USER";
    public const string PasswordVariable = "PL_DEV_PASSWORD";

    /// <summary>The variable that names the dev admin. Optional.</summary>
    public const string AdminUserVariable = "PL_DEV_ADMIN_USER";

    /// <summary>
    /// The dev admin when <see cref="AdminUserVariable"/> is not set. It is NOT "devadmin": that is the name of the old dev user, who is the dev
    /// MEMBER now (it owns the photos, and its library folder is named after it, so it cannot be renamed). Same text as
    /// <c>DevAdminDefaults.AdminUserName</c> of the conversion tool; a test compares them.
    /// </summary>
    public const string DefaultAdminUserName = "dev-server-admin";

    private DevCredentials(string userName, string password, string? adminUserName = null)
    {
        UserName = userName;
        Password = password;
        AdminUserName = string.IsNullOrWhiteSpace(adminUserName) ? DefaultAdminUserName : adminUserName.Trim();
    }

    /// <summary>The dev MEMBER's name (PL_DEV_USER).</summary>
    public string UserName { get; }

    /// <summary>The dev password. The dev admin has the same one.</summary>
    public string Password { get; }

    /// <summary>The dev ADMIN's name (PL_DEV_ADMIN_USER, or <see cref="DefaultAdminUserName"/>).</summary>
    public string AdminUserName { get; }

    /// <summary>The dev ADMIN's login, for <c>admin/...</c> calls on a server that holds a copy of the dev library.</summary>
    public DevCredentials Admin => new(AdminUserName, Password);

    /// <summary>A login that is not the dev one (a made-up account of a check's own server).</summary>
    public static DevCredentials Create(string userName, string password) => new(userName, password);

    /// <summary>Reads the variables. If one is missing or empty, <paramref name="error"/> names it (never a value).</summary>
    /// <param name="readVariable">Gives the value of one environment variable, or null.</param>
    public static bool TryRead(Func<string, string?> readVariable, out DevCredentials? credentials, out string error)
    {
        credentials = null;
        var missing = new[] { UserVariable, PasswordVariable }
            .Where(name => string.IsNullOrEmpty(readVariable(name)))
            .ToList();

        if (missing.Count > 0)
        {
            error = $"Set the environment variable(s) {string.Join(" and ", missing)} to the dev login, then run again.";
            return false;
        }

        credentials = new DevCredentials(readVariable(UserVariable)!, readVariable(PasswordVariable)!, readVariable(AdminUserVariable));
        if (string.Equals(credentials.AdminUserName, credentials.UserName, StringComparison.OrdinalIgnoreCase))
        {
            credentials = null;
            error = $"{AdminUserVariable} must be a different name from {UserVariable}: the dev admin owns no photos, the dev member does.";
            return false;
        }

        error = "";
        return true;
    }

    /// <summary>
    /// The variable from this process; on Windows also from the user's saved variables, so a value set
    /// in System Properties works without restarting the terminal.
    /// </summary>
    public static string? ReadFromEnvironment(string name) =>
        Environment.GetEnvironmentVariable(name)
        ?? (OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) : null);

    /// <summary>Hides both values, so the login cannot end up in a log by accident.</summary>
    public override string ToString() => "DevCredentials (hidden)";
}
