using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace PhotoLibrary.VisualChecks.Windows;

/// <summary>
/// Stops a server that a check started the CLEAN way, like Ctrl+C in its window: the server says goodbye and closes its files. (Killing the
/// process is like a power cut.) A small helper PowerShell joins the server's hidden console and presses Ctrl+C there: this
/// tool cannot do that itself without losing its own console.
/// </summary>
public static class ConsoleStop
{
    /// <summary>The helper's script. Only for the process id of a server this tool started.</summary>
    public static string BuildScript(int processId) =>
        $$"""
        $ErrorActionPreference = 'Stop'
        Add-Type -Namespace Checks -Name Console -MemberDefinition @'
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool FreeConsole();
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool AttachConsole(uint processId);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetConsoleCtrlHandler(IntPtr handler, bool ignore);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GenerateConsoleCtrlEvent(uint key, uint group);
        '@
        [void][Checks.Console]::FreeConsole()
        if (-not [Checks.Console]::AttachConsole({{processId.ToString(CultureInfo.InvariantCulture)}})) { exit 2 }
        [void][Checks.Console]::SetConsoleCtrlHandler([IntPtr]::Zero, $true)
        if (-not [Checks.Console]::GenerateConsoleCtrlEvent(0, 0)) { exit 3 }
        Start-Sleep -Milliseconds 500
        exit 0
        """;

    /// <summary>Presses Ctrl+C in the console of the process. Wait for its end with <see cref="TempServer.WaitForExitAsync"/>.</summary>
    public static async Task PressCtrlCAsync(int processId, CancellationToken cancellationToken)
    {
        var script = Convert.ToBase64String(Encoding.Unicode.GetBytes(BuildScript(processId)));
        using var helper = Process.Start(new ProcessStartInfo("powershell.exe")
        {
            ArgumentList = { "-NoProfile", "-NonInteractive", "-EncodedCommand", script },
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new VisualCheckException("Cannot start PowerShell for the clean stop.");
        await helper.WaitForExitAsync(cancellationToken);
        if (helper.ExitCode != 0)
        {
            throw new VisualCheckException($"The clean stop did not work (helper exit code {helper.ExitCode}).");
        }
    }
}
