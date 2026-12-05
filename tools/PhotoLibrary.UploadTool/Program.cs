using System.Text;
using PhotoLibrary.UploadTool;

const string PasswordVariable = "UPLOADTOOL_PASSWORD";

if (args is [] or ["--help"] or ["-h"])
{
    Console.WriteLine(UploadToolOptions.Usage);
    return 0;
}

if (!UploadToolOptions.TryParse(args, out var options, out var error))
{
    Console.Error.WriteLine(error);
    Console.Error.WriteLine("Run with --help to see all options.");
    return 2;
}

// Not a command-line argument: those stay in the shell history.
var password = Environment.GetEnvironmentVariable(PasswordVariable) ?? ReadPassword($"Password for {options!.UserName}: ");

// Ctrl+C stops cleanly. Files already uploaded stay on the server; the next run skips them.
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

// The last piece of a file also waits until the server has checked and saved it (a big video takes a while).
using var http = new HttpClient { BaseAddress = options!.Server, Timeout = TimeSpan.FromMinutes(10) };

try
{
    var summary = await new FolderUploader(http, Console.Out).RunAsync(options, password, stop.Token);
    summary.Print(Console.Out);
    return summary.NotSaved.Count == 0 ? 0 : 1;
}
catch (UploadToolException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}
catch (HttpRequestException ex)
{
    Console.Error.WriteLine($"Cannot reach the server at {options.Server}: {ex.Message}");
    return 2;
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    Console.Error.WriteLine("Stopped. Run the tool again to continue: files already on the server are skipped.");
    return 3;
}

/// <summary>Reads the password without showing it on the screen.</summary>
static string ReadPassword(string prompt)
{
    Console.Write(prompt);
    if (Console.IsInputRedirected)
    {
        return Console.ReadLine() ?? "";
    }

    var password = new StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
        {
            Console.WriteLine();
            return password.ToString();
        }

        if (key.Key == ConsoleKey.Backspace)
        {
            if (password.Length > 0)
            {
                password.Length--;
            }
        }
        else if (!char.IsControl(key.KeyChar))
        {
            password.Append(key.KeyChar);
        }
    }
}
