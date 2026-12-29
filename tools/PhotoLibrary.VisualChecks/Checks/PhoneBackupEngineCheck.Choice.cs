using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

// Task 5.2c: the engine follows the backup choice. The test folder gets a pretend camera folder and a pretend WhatsApp folder.
public sealed partial class PhoneBackupEngineCheck
{
    private const string CameraFolder = "DCIM/Camera";
    private const string WhatsAppFolder = "Android/media/com.whatsapp/WhatsApp-Images"; // no space: the page's commands are split at spaces

    /// <summary>One run with what the page says at its end. Fails the check (and gives null) when it does not end.</summary>
    private async Task<EngineView?> RunChoiceAsync(string step, string choice, string expectedKind)
    {
        await CommandAsync($"choice {choice}");
        await CommandAsync("counters");
        await TapEngineAsync("engine-run");
        var done = await WaitRunEndedAsync(TimeSpan.FromMinutes(10));
        _run.Check(done is not null && done.Kind == expectedKind, $"{step}. A run with \"{choice}\" ends as {expectedKind} ({done?.Kind}: {done?.Message})");
        return done;
    }

    private async Task Step4ChoiceAsync()
    {
        var run = _run;
        run.Note("---- 4b. the backup choice: camera only, everything, camera only again ----");
        await ResetAllAsync();
        foreach (var file in new[] { $"{CameraFolder}/cam-1.mp4", $"{CameraFolder}/cam-2.mp4", $"{WhatsAppFolder}/wa-1.mp4", $"{WhatsAppFolder}/wa-2.mp4" })
        {
            await CommandAsync($"make {file} 1024 video");
        }

        var (http, api) = await PcApiAsync();
        using (http)
        {
            var before = await CountLibraryAsync(api);
            if (await RunChoiceAsync("4b", "camera", "Complete") is not { } camera)
            {
                return;
            }

            run.Check(camera.Uploaded == 2 && camera.BackedUp == 2 && await CountLibraryAsync(api) == before + 2, $"4b. Only the 2 camera videos are sent ({camera.Uploaded} sent, {camera.BackedUp} backed up)");
            run.Check(camera.Outside == 2 && camera.Waiting == 0, $"4b. The 2 WhatsApp videos are outside the choice and not waiting ({camera.Outside} outside, {camera.Waiting} waiting)");
            run.Check(camera.Albums == "WhatsApp-Images=2", $"4b. \"Not backed up\" names the album and the count ({camera.Albums})");
            run.Check(camera.ItemsRead.All(i => i.StartsWith(CameraFolder, StringComparison.Ordinal)), $"4b. No WhatsApp video was read ({string.Join(", ", camera.ItemsRead)})");
            await _d.ShotAsync("4b-camera-only");

            if (await RunChoiceAsync("4b", "everything", "Complete") is not { } everything)
            {
                return;
            }

            run.Check(everything.Uploaded == 2 && everything.BackedUp == 4 && everything.Outside == 0, $"4b. Everything: the 2 WhatsApp videos follow ({everything.Uploaded} sent, {everything.BackedUp} backed up, {everything.Outside} outside)");
            run.Check(everything.ItemsRead.All(i => i.StartsWith(WhatsAppFolder, StringComparison.Ordinal)), $"4b. No camera video was read again ({string.Join(", ", everything.ItemsRead)})");

            var mark = AllRequests().Count;
            if (await RunChoiceAsync("4b", "camera", "Complete") is not { } again)
            {
                return;
            }

            run.Check(again.Uploaded == 0 && again.BackedUp == 4 && again.Outside == 2 && again.Albums.Length == 0, $"4b. Back to camera only: all 4 still count as backed up ({again.BackedUp} backed up, {again.Outside} outside)");
            run.Check(await CountLibraryAsync(api) == before + 4, "4b. The server still has all 4 (nothing is deleted when the choice changes)");
            var requests = (await SettledRequestsAsync()).Skip(mark).ToList();
            run.Check(requests.All(r => r.Method != "DELETE"), "4b. The server saw no DELETE request");
        }
    }

    private async Task Step9ChoiceAsync()
    {
        var run = _run;
        run.Note("---- 9c. camera only: no camera photos found, and a half upload that is outside the choice ----");
        await EmptyServerLibraryAsync();
        await RestartServerAsync([]);
        await ResetAllAsync();
        await CommandAsync($"make {WhatsAppFolder}/wa-3.mp4 1024 video");
        if (await RunChoiceAsync("9c", "camera", "NothingInChoice") is not { } nothing)
        {
            return;
        }

        run.Check(nothing.NothingInChoice && nothing.Uploaded == 0 && !nothing.Message.Contains("complete", StringComparison.OrdinalIgnoreCase),
            $"9c. No camera photos but another video: the summary says so and it is not \"Backup complete\" (\"{nothing.Message}\")");
        await _d.ShotAsync("9c-no-camera-photos");

        await ResetAllAsync();
        var empty = await RunChoiceAsync("9c", "camera", "Complete");
        run.Check(empty is { NothingInChoice: false }, "9c. A phone with no photos at all gets no warning");

        // A WhatsApp video is half sent, then the choice changes to camera only.
        var name = $"{WhatsAppFolder}/wa-big.mp4";
        var size = await PrepareBigUploadAsync(name);
        if (await RunUntilPartlySentAsync(size) is null)
        {
            run.Check(false, "9c. The big WhatsApp video did not start to be sent");
            return;
        }

        await TapEngineAsync("engine-stop");
        var stopped = await WaitRunEndedAsync(TimeSpan.FromMinutes(2));
        run.Check(stopped is { Kind: "Stopped" } && stopped.Item("wa-big.mp4") is { State: "Uploading", Offset: > 0 }, $"9c. Stopped in the middle of the upload ({stopped?.Item("wa-big.mp4")?.State}, {stopped?.Item("wa-big.mp4")?.Offset} of {size} bytes)");
        await CommandAsync($"make {CameraFolder}/cam-3.mp4 1024 video");
        var mark = AllRequests().Count;
        if (await RunChoiceAsync("9c", "camera", "Complete") is not { } dropped)
        {
            return;
        }

        var item = dropped.Item("wa-big.mp4");
        run.Check(item is { State: "Hashed", Offset: 0, Tries: 0 } && item.Sha.Length == 64, $"9c. The half upload is forgotten, the fingerprint is kept ({item?.State}, offset {item?.Offset}, tries {item?.Tries})");
        run.Check(dropped.Uploaded == 1 && dropped.Waiting == 0, $"9c. Only the camera video is sent ({dropped.Uploaded} sent, {dropped.Waiting} waiting)");
        var requests = (await SettledRequestsAsync()).Skip(mark).ToList();
        var deletes = BackupCheckRules.Count(requests, "DELETE", "/api/v1/uploads");
        run.Check(deletes == 1 && requests.Count(r => r.Method == "DELETE") == 1, $"9c. The server was asked once to drop the half upload, and to delete nothing else ({deletes})");
    }
}
