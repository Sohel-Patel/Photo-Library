using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 4.2b: the server never opens a folder that is not its library. A real server process on a temporary folder
/// (<see cref="TempServer"/>, prefix <c>4.2-</c>, its own config file, port of <c>--server</c>); nothing of the real
/// %ProgramData% config, <c>.devdata</c> or the gate folder is touched. The "disk" is unplugged by renaming the library
/// folder away while the server is off, and plugged in again by renaming it back while the server runs.
/// <list type="number">
/// <item>Normal start on a new folder: marker and <c>LibraryId</c> are made.</item>
/// <item>Folder renamed away: "library not found" mode, <c>server/info</c> 503, the page says why (desktop and phone size),
/// and nothing is created in or around the folder.</item>
/// <item>Folder renamed back: the page, still open, leaves the message by itself (the setup page of a new library comes up).</item>
/// <item>The config names another library: a different message; nothing changes in the folder; put right, the server starts.</item>
/// <item>A broken marker file: refused, the file is kept as it is.</item>
/// <item>The manual move: the folder is copied and StorageRoot points at the copy: it starts normally, same id.</item>
/// </list>
/// </summary>
public sealed class LibraryNotFoundCheck : IVisualCheck
{
    private const string Card = "[data-testid=library-not-found]";
    private const string OtherId = "ffffffffffffffffffffffffffffffff";

    public string Name => "4.2";

    public string Description => "Library not found: missing disk, wrong library and broken marker keep the server from opening the folder; the page says why; it starts by itself when the disk is back";

    public bool NeedsLogin => false;

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        run.ExpectErrorAnswer("/api/v1/server/info", 503); // the "library not found" mode answers 503 on purpose
        run.ExpectErrorAnswer("/api/v1/", 503);

        await using var server = await TempServer.StartAsync(run.Server, cancellationToken, prefix: "4.2-", makeConfigJson: BuildConfig);
        var library = Path.Combine(server.Folder, "library");
        var away = Path.Combine(server.Folder, "library-away"); // where the library is while the "disk is not connected"
        var markerFile = Path.Combine(library, "photolibrary-library.json");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        // 1. A normal start on a folder that did not exist: the server makes it, with a marker and the same id in the config.
        var info = await ReadInfoAsync(http, server);
        run.Check(info.Status == HttpStatusCode.OK, $"1: a new folder starts normally (server/info {(int)info.Status})");
        run.Check(File.Exists(markerFile), "1: the new library has its marker file");
        var libraryId = ReadConfig(server)["LibraryId"]?.GetValue<string>();
        run.Check(System.Text.RegularExpressions.Regex.IsMatch(libraryId ?? "", "^[0-9a-f]{32}$"), "1: the config file got the library id");
        run.Check(File.ReadAllText(markerFile).Contains(libraryId ?? "?", StringComparison.OrdinalIgnoreCase), "1: the marker names the same library");

        // 2. The disk is "unplugged": the server is off, the folder goes away, the server starts.
        await server.StopServerAsync();
        await MoveFolderAsync(library, away);
        var awayBefore = Snapshot(away);
        var configBefore = File.ReadAllText(server.ConfigFile);
        var startedAt = DateTime.UtcNow;
        await server.StartServerAsync(cancellationToken);
        var missing = await ReadInfoAsync(http, server);
        run.Check(missing.Status == HttpStatusCode.ServiceUnavailable, $"2: missing folder: server/info answers 503 (got {(int)missing.Status})");
        run.Check(missing.Problem?.Reason == "NotFound", $"2: the reason is NotFound (got {missing.Problem?.Reason})");
        run.Check(!Directory.Exists(library), "2: the missing folder was NOT created");
        run.Check(!Directory.Exists(Path.Combine(server.Folder, "library", "data")), "2: no database folder was made");
        run.Check(Snapshot(away) == awayBefore, "2: the library (renamed away) is unchanged");
        run.Check(File.ReadAllText(server.ConfigFile) == configBefore, "2: the config file is unchanged");
        run.Check((await http.GetAsync(new Uri(server.Address, "api/v1/timeline/buckets"))).StatusCode == HttpStatusCode.ServiceUnavailable,
            "2: every other API address answers 503 too");

        var desktop = await OpenPageAsync(run, server, 1280, 800, isMobile: false);
        var phone = await OpenPageAsync(run, server, 390, 844, isMobile: true);
        await AssertMessageAsync(run, desktop, "desktop", "Your photo library was not found", library, mentionsDisk: true);
        await AssertMessageAsync(run, phone, "phone", "Your photo library was not found", library, mentionsDisk: true);
        await run.ScreenshotAsync(desktop, "2-missing-disk-desktop.png");
        await run.ScreenshotAsync(phone, "2-missing-disk-phone.png");

        // 3. The disk is plugged in again while the server runs. The server looks again by itself (3 seconds in this check).
        var pluggedAt = DateTime.UtcNow;
        Directory.Move(away, library);
        var back = await WaitForAsync(async () => (await ReadInfoAsync(http, server)).Status == HttpStatusCode.OK, TimeSpan.FromSeconds(60));
        run.Check(back, $"3: the disk is back: the server starts normally by itself ({(DateTime.UtcNow - pluggedAt).TotalSeconds:0.0} s, no restart by hand)");
        run.Check(await WaitForAsync(async () => await desktop.Locator(Card).CountAsync() == 0, TimeSpan.FromSeconds(30)),
            "3: the open page (desktop) leaves the message by itself");
        run.Check(await WaitForAsync(async () => await phone.Locator(Card).CountAsync() == 0, TimeSpan.FromSeconds(30)),
            "3: the open page (phone size) leaves the message by itself");
        run.Check(desktop.Url.EndsWith("/setup", StringComparison.Ordinal), $"3: the page shows the setup wizard of the new library ({desktop.Url})");
        await run.ScreenshotAsync(desktop, "3-disk-back-desktop.png");
        run.Check(Directory.Exists(Path.Combine(library, "data")), "3: the library works normally again (its database folder exists)");
        run.Check(ReadConfig(server)["LibraryId"]?.GetValue<string>() == libraryId, "3: the config still names the same library");

        // 4. The config names ANOTHER library than the folder holds.
        await server.StopServerAsync();
        var markerBefore = File.ReadAllText(markerFile);
        var libraryBefore = Snapshot(library);
        SetConfigId(server, OtherId);
        await server.StartServerAsync(cancellationToken);
        var other = await ReadInfoAsync(http, server);
        run.Check(other.Status == HttpStatusCode.ServiceUnavailable && other.Problem?.Reason == "OtherLibrary",
            $"4: another library: refused (got {(int)other.Status} {other.Problem?.Reason})");
        run.Check(Snapshot(library) == libraryBefore, "4: nothing in the folder changed (not a file, not a size)");
        run.Check(File.ReadAllText(markerFile) == markerBefore, "4: the marker file is the same");
        var otherDesktop = await OpenPageAsync(run, server, 1280, 800, isMobile: false);
        var otherPhone = await OpenPageAsync(run, server, 390, 844, isMobile: true);
        await AssertMessageAsync(run, otherDesktop, "desktop", "This folder holds a different library", library, mentionsDisk: false);
        await AssertMessageAsync(run, otherPhone, "phone", "This folder holds a different library", library, mentionsDisk: false);
        await run.ScreenshotAsync(otherDesktop, "4-other-library-desktop.png");
        await run.ScreenshotAsync(otherPhone, "4-other-library-phone.png");

        await server.StopServerAsync();
        SetConfigId(server, libraryId!); // the owner puts the config right
        await server.StartServerAsync(cancellationToken);
        run.Check((await ReadInfoAsync(http, server)).Status == HttpStatusCode.OK, "4: with the right id in the config the server starts normally");

        // 5. A broken marker file: refused, and never replaced by a new one.
        await server.StopServerAsync();
        File.WriteAllText(markerFile, "{ this is not a marker");
        var brokenBefore = Snapshot(library);
        await server.StartServerAsync(cancellationToken);
        var broken = await ReadInfoAsync(http, server);
        run.Check(broken.Status == HttpStatusCode.ServiceUnavailable && broken.Problem?.Reason == "BrokenMarker",
            $"5: broken marker: refused (got {(int)broken.Status} {broken.Problem?.Reason})");
        run.Check(Snapshot(library) == brokenBefore && File.ReadAllText(markerFile) == "{ this is not a marker", "5: the broken file was not replaced and nothing was added");
        var brokenPhone = await OpenPageAsync(run, server, 390, 844, isMobile: true);
        await AssertMessageAsync(run, brokenPhone, "phone", "The library's marker file is damaged", library, mentionsDisk: false);
        await run.ScreenshotAsync(brokenPhone, "5-broken-marker-phone.png");

        await server.StopServerAsync();
        File.WriteAllText(markerFile, markerBefore); // the owner puts the file back from a copy
        await server.StartServerAsync(cancellationToken);
        run.Check((await ReadInfoAsync(http, server)).Status == HttpStatusCode.OK, "5: with the marker file put back the server starts normally");

        // 6. The manual move (README guide): copy the whole folder, point StorageRoot at the copy, start. The marker travels
        //    with the folder, so the config id still matches: "Ok", no refusal, no new id.
        await server.StopServerAsync();
        var copy = Path.Combine(server.Folder, "library-copy");
        await Task.Run(() => CopyFolder(library, copy), cancellationToken);
        var config = ReadConfig(server);
        config["StorageRoot"] = copy;
        File.WriteAllText(server.ConfigFile, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        await server.StartServerAsync(cancellationToken);
        run.Check((await ReadInfoAsync(http, server)).Status == HttpStatusCode.OK, "6: a copied library folder, with StorageRoot pointing at the copy, starts normally");
        run.Check(File.ReadAllText(Path.Combine(copy, "photolibrary-library.json")) == markerBefore, "6: the copy keeps the same marker (no new id was made)");
        run.Check(ReadConfig(server)["LibraryId"]?.GetValue<string>() == libraryId, "6: the config id is still the old one");

        run.Note($"the whole check took {(DateTime.UtcNow - startedAt).TotalSeconds:0} s from the first refusal");
        run.CheckBrowserErrors();
    }

    // The stopped server may hold the database file for a moment longer: try again for a few seconds, like a person would.
    private static async Task MoveFolderAsync(string from, string to)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 40)
            {
                await Task.Delay(250);
            }
        }
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var directory in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, directory)));
        }

        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
        }
    }

    private static string BuildConfig(string folder, int port) =>
        new JsonObject
        {
            ["StorageRoot"] = Path.Combine(folder, "library"),
            ["Port"] = port,
            ["LibraryRecheckSeconds"] = 3,
        }.ToJsonString();

    private static JsonObject ReadConfig(TempServer server) => JsonNode.Parse(File.ReadAllText(server.ConfigFile))!.AsObject();

    private static void SetConfigId(TempServer server, string id)
    {
        var config = ReadConfig(server);
        config["LibraryId"] = id;
        File.WriteAllText(server.ConfigFile, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private sealed record InfoAnswer(HttpStatusCode Status, LibraryNotFoundResponse? Problem);

    private static async Task<InfoAnswer> ReadInfoAsync(HttpClient http, TempServer server)
    {
        using var response = await http.GetAsync(new Uri(server.Address, "api/v1/server/info"));
        var problem = response.StatusCode == HttpStatusCode.ServiceUnavailable
            ? await response.Content.ReadFromJsonAsync<LibraryNotFoundResponse>()
            : null;
        return new(response.StatusCode, problem);
    }

    private static async Task<IPage> OpenPageAsync(CheckRun run, TempServer server, int width, int height, bool isMobile)
    {
        var page = await run.NewPageAsync(width, height, isMobile);
        await page.GotoAsync(server.Address.AbsoluteUri);
        await page.Locator(Card).WaitForAsync(new LocatorWaitForOptions { Timeout = 60_000 });
        return page;
    }

    private static async Task AssertMessageAsync(CheckRun run, IPage page, string size, string headline, string folder, bool mentionsDisk)
    {
        var text = await page.Locator(Card).InnerTextAsync();
        run.Check(text.Contains(headline, StringComparison.Ordinal), $"[{size}] the page says \"{headline}\"");
        run.Check(text.Contains(folder, StringComparison.OrdinalIgnoreCase), $"[{size}] the page names the folder it looks at");
        run.Check(!mentionsDisk || text.Contains("The disk may not be connected", StringComparison.Ordinal), $"[{size}] the page says what may be wrong");
        run.Check(text.Contains("What to do", StringComparison.Ordinal) && await page.Locator("[data-testid=library-not-found-steps] li").CountAsync() >= 2,
            $"[{size}] the page lists what to do");
        run.Check(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth"),
            $"[{size}] nothing is wider than the screen (no sideways scrolling)");
    }

    private static async Task<bool> WaitForAsync(Func<Task<bool>> condition, TimeSpan limit)
    {
        var until = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < until)
        {
            try
            {
                if (await condition())
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or PlaywrightException)
            {
                // The server is just restarting.
            }

            await Task.Delay(250);
        }

        return false;
    }

    // Every file and folder with its size: two equal snapshots mean nothing was made, changed or removed.
    private static string Snapshot(string folder) =>
        string.Join("\n", Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => $"{Path.GetRelativePath(folder, path)}|{(File.Exists(path) ? new FileInfo(path).Length : -1)}"));
}
