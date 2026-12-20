using PhotoLibrary.DevDataConvert;

// One-time developer tool (task 4.6c). Run it with the dev server STOPPED:
//   dotnet run --project tools/PhotoLibrary.DevDataConvert                       converts <repo>\.devdata (once)
//   dotnet run --project tools/PhotoLibrary.DevDataConvert -- --make-trial-copy   makes a migrated copy in .local\devdata-trial
//   dotnet run --project tools/PhotoLibrary.DevDataConvert -- --trial             converts that copy instead (to try the tool first)
// It converts <repo>\.devdata: the dev user (PL_DEV_USER) becomes a normal member, a new admin (PL_DEV_ADMIN_USER) is made with the
// dev password (PL_DEV_PASSWORD). Docs: developer guide, "The dev library after the admin change".

static string? Variable(string name) =>
    Environment.GetEnvironmentVariable(name)
    ?? (OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) : null);

var repoRoot = FindRepoRoot(AppContext.BaseDirectory);
if (repoRoot is null)
{
    Console.Error.WriteLine("Run this tool from inside the repository (no PhotoLibrary.slnx found above it).");
    return 2;
}

var user = Variable("PL_DEV_USER");
var password = Variable("PL_DEV_PASSWORD");
if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password))
{
    Console.Error.WriteLine("Set the environment variables PL_DEV_USER and PL_DEV_PASSWORD to the dev login, then run again.");
    return 2;
}

var adminName = Variable("PL_DEV_ADMIN_USER");
if (string.IsNullOrWhiteSpace(adminName))
{
    adminName = DevAdminDefaults.AdminUserName;
}

var trial = args.Contains("--trial");
var makeTrialCopy = args.Contains("--make-trial-copy");
if (args.Except(["--trial", "--make-trial-copy"]).Any() || (trial && makeTrialCopy))
{
    Console.Error.WriteLine("Use no argument (convert .devdata), --make-trial-copy, or --trial.");
    return 2;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

try
{
    if (makeTrialCopy)
    {
        await TrialCopy.MakeAsync(repoRoot, Console.Out, stop.Token);
        return 0;
    }

    // A trial pretends that .local\devdata-trial is the repository, so the same "only <repo>\.devdata" rule applies to the copy.
    var target = trial ? TrialCopy.TrialRootOf(repoRoot) : repoRoot;
    var options = new ConvertOptions(
        target, Path.Combine(target, ".devdata"), user, adminName, password, DevDataConverter.ReadDevServerPort(repoRoot));
    Console.WriteLine(trial ? "TRIAL RUN on " + target : "REAL RUN on " + target);
    var result = await new DevDataConverter(Console.Out).RunAsync(options, stop.Token);
    return result.Status is ConvertStatus.Converted or ConvertStatus.AlreadyConverted ? 0 : 1;
}
catch (ConvertRefusedException refusal)
{
    Console.Error.WriteLine("REFUSED: " + refusal.Message);
    return 3;
}

static string? FindRepoRoot(string start)
{
    for (var folder = new DirectoryInfo(start); folder is not null; folder = folder.Parent)
    {
        if (File.Exists(Path.Combine(folder.FullName, "PhotoLibrary.slnx")))
        {
            return folder.FullName;
        }
    }

    return null;
}
