#if DEBUG
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile.Connect;

// DEBUG BUILDS ONLY. This whole file sits inside one #if DEBUG, and the only place that uses it (MauiProgram) does too, so a Release app has no class, no
// file name and no code path for it (a test proves it).
//
// Why it exists: the Android emulator cannot hear announcements of the home network. Check 4.9 Part C writes made-up ones into the file
// "pretend-announcements.json" in the app's private folder (adb run-as works on a Debug app only). It takes the place of the LISTENING only: every address
// rule, every limit and the proof stay switched on, so it can never make the app accept a server that has no right proof.

/// <summary>Takes the place of the listening while the file <c>pretend-announcements.json</c> exists in the app's private folder.</summary>
public sealed class DebugAnnouncementFile(IServerDiscovery real, string folder) : IServerDiscovery
{
    public const string FileName = "pretend-announcements.json";

    public async IAsyncEnumerable<IFoundAnnouncement> ListenAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var path = Path.Combine(folder, FileName);
        if (!File.Exists(path))
        {
            await foreach (var announcement in real.ListenAsync(cancellationToken))
            {
                yield return announcement;
            }

            yield break;
        }

        var lines = JsonSerializer.Deserialize<List<Pretend>>(await File.ReadAllTextAsync(path, cancellationToken), JsonSerializerOptions.Web) ?? [];
        foreach (var line in lines)
        {
            yield return line;
        }

        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); // like the real one: listens until it is told to stop
    }

    private sealed record Pretend(string? Name, string? Address, int Port, Dictionary<string, string>? Text) : IFoundAnnouncement
    {
        public Task<AnnouncementDetails?> ReadAsync(CancellationToken cancellationToken) =>
            Task.FromResult<AnnouncementDetails?>(new AnnouncementDetails(
                IPAddress.TryParse(Address, out var address) ? [address] : [],
                Port,
                [.. (Text ?? []).Select(entry => new KeyValuePair<string, byte[]?>(entry.Key, Encoding.UTF8.GetBytes(entry.Value)))]));
    }
}
#endif
