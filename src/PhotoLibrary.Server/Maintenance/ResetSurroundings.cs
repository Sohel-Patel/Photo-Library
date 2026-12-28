using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using PhotoLibrary.Server.WindowsService;

namespace PhotoLibrary.Server.Maintenance;

/// <summary>
/// The console of the admin password reset (task 4.10d). Behind an interface so the tests can "type"; the real one reads the
/// password with the keys hidden (<see cref="SystemResetConsole"/>).
/// </summary>
public interface IResetConsole
{
    /// <summary>False when the input comes from a file or a pipe: a password must never come from there (owner's answer Q10).</summary>
    bool IsInteractive { get; }

    void WriteLine(string text = "");

    void Write(string text);

    /// <summary>A line the person typed (shown on the screen). Null at the end of the input.</summary>
    string? ReadLine();

    /// <summary>A password: every key is shown as <c>*</c>. Null at the end of the input.</summary>
    string? ReadHidden();
}

/// <summary>The things of the PC that the reset asks about or uses (task 4.10d). Tests give a fake one.</summary>
public interface IResetMachine
{
    /// <summary>An elevated Administrator (Windows) or root (Linux).</summary>
    bool IsAdministrator { get; }

    /// <summary>Starts this program again as Administrator in a new window (one UAC prompt). False when it was refused.</summary>
    bool TryStartAsAdministrator(IReadOnlyList<string> arguments);

    /// <summary>The Windows user who runs the reset, for the log ("PC\\Name").</summary>
    string UserName { get; }

    /// <summary>"running", "stopped", or null when the service is not installed (or this is not Windows).</summary>
    string? ServiceState();

    /// <summary>One line in the Windows Event Log; nothing when the source does not exist.</summary>
    void WriteEventLog(string message);
}

/// <summary>The real console. The password is read key by key and never shown.</summary>
public sealed class SystemResetConsole : IResetConsole
{
    public bool IsInteractive => !Console.IsInputRedirected;

    public void WriteLine(string text = "") => Console.WriteLine(text);

    public void Write(string text) => Console.Write(text);

    public string? ReadLine() => Console.ReadLine();

    public string? ReadHidden()
    {
        if (Console.IsInputRedirected)
        {
            return Console.ReadLine(); // only the Debug-only check mode gets here (see AdminPasswordReset)
        }

        var text = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return text.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (text.Length > 0)
                {
                    text.Length--;
                    Console.Write("\b \b");
                }

                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                text.Append(key.KeyChar);
                Console.Write('*');
            }
        }
    }
}

/// <summary>The real PC.</summary>
public sealed class SystemResetMachine : IResetMachine
{
    public bool IsAdministrator => Environment.IsPrivilegedProcess;

    public string UserName =>
        OperatingSystem.IsWindows() ? WindowsIdentity.GetCurrent().Name : Environment.UserName;

    public bool TryStartAsAdministrator(IReadOnlyList<string> arguments)
    {
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is not { } program)
        {
            return false;
        }

        var start = new ProcessStartInfo(program) { UseShellExecute = true, Verb = "runas" };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(start);
            return process is not null;
        }
        catch (Win32Exception)
        {
            return false; // the person clicked "No" in the UAC prompt
        }
    }

    public string? ServiceState()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var service = new ServiceController(WindowsServiceSetup.ServiceName);
            return service.Status == ServiceControllerStatus.Running ? "running" : "stopped";
        }
        catch (InvalidOperationException)
        {
            return null; // not installed
        }
    }

    public void WriteEventLog(string message) => WindowsEventLogWriter.TryWriteAdminPasswordReset(message);
}
