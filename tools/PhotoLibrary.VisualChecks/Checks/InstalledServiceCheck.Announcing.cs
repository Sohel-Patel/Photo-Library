using PhotoLibrary.VisualChecks.Windows;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>Part B, task 4.9c: the INSTALLED service on the home network, its key file, and its Windows profile after the uninstall.</summary>
public sealed partial class InstalledServiceCheck
{
    private sealed partial class PartB
    {
        private async Task AnnouncementAsync()
        {
            var info = await WaitForInfoAsync(TimeSpan.FromSeconds(30));
            var serverId = info?.ServerId ?? throw new VisualCheckException("server/info has no server id after the setup");
            await using var phone = new MdnsListener();

            var stopAt = DateTime.UtcNow;
            await WindowsMachine.RunAsync("sc.exe", ["stop", InstalledNames.ServiceName], cancellationToken);
            var status = await WaitForStateAsync(ServiceStatus.Stopped, TimeSpan.FromSeconds(30));
            var goodbye = await phone.WaitForAsync(stopAt, heard => heard.IsGoodbye, TimeSpan.FromSeconds(2), cancellationToken);
            run.Check(status.State == ServiceStatus.Stopped && goodbye is not null, $"B10c sc stop: the service says goodbye on the home network ({status})");

            var startAt = DateTime.UtcNow;
            await WindowsMachine.RunAsync("sc.exe", ["start", InstalledNames.ServiceName], cancellationToken);
            await WaitForRunningAsync(TimeSpan.FromSeconds(60));
            var hello = await phone.WaitForAsync(startAt, heard => !heard.IsGoodbye, TimeSpan.FromSeconds(60), cancellationToken);
            var problems = hello is null ? ["nothing was heard; is this PC's network \"Private\"?"] : MdnsListener.Problems(hello.Message, serverId, Port, phone.OwnIPv4, HttpsPort);
            run.Check(problems.Count == 0,
                $"B10c sc start: the service is announced with only its type, id, port {Port}, HTTPS port {HttpsPort} and address{(problems.Count == 0 ? "" : $" ({string.Join("; ", problems)})")}");

            var keyFile = Path.Combine(library, "data", "server-identity.key");
            run.Check(File.Exists(keyFile) && !CanRead(keyFile), "B10c the server's key file is there, and even this Administrator check may not read it");
            run.Check(!LibraryLog().Any(line => line.Contains("server key file", StringComparison.OrdinalIgnoreCase)), "B10c the service's log has no complaint about its key file");
            run.Check(await WaitForInfoAsync(TimeSpan.FromSeconds(60)) is not null, "B10c the service answers again");
        }

        private static bool CanRead(string file)
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>The service's Windows profile is gone, or Windows removes it at the next restart. The check says which of the two it was.</summary>
        private async Task CheckProfileGoneAsync()
        {
            var logFile = Path.Combine(tempFolder, "uninstall.log");
            var lines = File.Exists(logFile)
                ? (await File.ReadAllLinesAsync(logFile, cancellationToken)).Where(line => line.Contains("Service profile", StringComparison.Ordinal)).ToList()
                : [];
            foreach (var line in lines)
            {
                run.Note("uninstall log: " + line.Trim());
            }

            var exists = WindowsMachine.ServiceProfileExists();
            var waits = await WindowsMachine.ProfileTaskExistsAsync(cancellationToken);
            run.Check(ProfileIsCleanedUp(exists, waits, lines), exists
                ? $"B13 the service's Windows profile ({InstalledNames.ProfileFolder}) is still in use; Windows removes it at the NEXT RESTART (task: {(waits ? "there" : "MISSING")})"
                : $"B13 the service's Windows profile ({InstalledNames.ProfileFolder}) is GONE (entry and folder)");
        }
    }

    /// <summary>Gone and no task left behind; or still there, but with the task for the next restart AND a line about it in the uninstall log.</summary>
    public static bool ProfileIsCleanedUp(bool profileExists, bool taskExists, IReadOnlyList<string> logLines) =>
        profileExists
            ? taskExists && logLines.Any(line => line.Contains("next restart", StringComparison.Ordinal))
            : !taskExists && logLines.Count > 0;
}
