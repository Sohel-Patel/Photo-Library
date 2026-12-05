namespace PhotoLibrary.VisualChecks;

/// <summary>
/// The dev login, read from the environment variables PL_DEV_USER and PL_DEV_PASSWORD.
/// It is never printed: <see cref="ToString"/> hides both values, and error messages only name the variables.
/// </summary>
public sealed class DevCredentials
{
    public const string UserVariable = "PL_DEV_USER";
    public const string PasswordVariable = "PL_DEV_PASSWORD";

    private DevCredentials(string userName, string password)
    {
        UserName = userName;
        Password = password;
    }

    public string UserName { get; }

    public string Password { get; }

    /// <summary>Reads both variables. If one is missing or empty, <paramref name="error"/> names it (never a value).</summary>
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

        credentials = new DevCredentials(readVariable(UserVariable)!, readVariable(PasswordVariable)!);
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
