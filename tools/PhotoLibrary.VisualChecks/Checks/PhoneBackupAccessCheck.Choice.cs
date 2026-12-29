using System.Globalization;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 5.2d, check 3.8 <b>Part B, step B12</b>: "What to back up" with real finger taps. Pretend camera, WhatsApp and screenshot files; the
/// question (and Back on it), the warning when there is no camera photo, "Camera only" sends only the camera files, the choice is locked while
/// a backup runs, "Everything" sends the rest, no backup starts by itself, and the server never loses a file. The step deletes only the files
/// it put on the phone itself.
/// </summary>
public sealed partial class PhoneBackupAccessCheck
{
    private const string ChoiceCameraFolder = "/sdcard/DCIM/Camera";
    private const string ChoiceWhatsAppFolder = "/sdcard/Pictures/PL-check-WhatsApp";
    private const string ChoiceScreenshotFolder = "/sdcard/Pictures/Screenshots";

    private Task<bool> ChoiceIsAsync(string choice) =>
        _d.Page.EvaluateAsync<bool>($"() => document.querySelector('[data-testid=backup-choice-{choice}]')?.checked === true");

    /// <summary>Taps a choice and waits for its question; gives the question's text.</summary>
    private async Task<string?> AskChoiceOnPhoneAsync(string choice)
    {
        await _d.TapAsync($"[data-testid=backup-choice-{choice}]");
        return await _d.WaitAsync("confirm-dialog", 20) ? await TextOfAsync("confirm-message") : null;
    }

    private async Task SayYesAndWaitForTheCheckAsync()
    {
        await _d.TapAsync("[data-testid=confirm-ok]");
        await WaitGoneAsync("confirm-dialog");
        await _d.WaitConditionAsync(
            "document.querySelector('[data-testid=count-waiting]') !== null && !(document.querySelector('[data-testid=backup-headline]')?.textContent ?? '').includes('Checking')",
            TimeSpan.FromSeconds(60));
    }

    private async Task PushChoiceFileAsync(TestFile file, string folder, List<string> pushed)
    {
        var path = $"{folder}/{file.Name}";
        await _adb.RunAsync(["shell", $"mkdir -p {folder}"], _token);
        await _adb.RunAsync(["push", file.LocalPath, path], _token);
        pushed.Add(path);
        await _adb.RunAsync(["shell", "am", "broadcast", "-a", "android.intent.action.MEDIA_SCANNER_SCAN_FILE", "-d", $"file://{path}"], _token);
    }

    private async Task StepB12BackupChoiceAsync()
    {
        var run = _run;
        var d = _d;
        run.Note("---- B12. What to back up: camera only, then everything ----");

        TestFile Picture(string name, int seed) => Describe(MakePictureWithPlace(name, seed), hasPlace: true, isVideo: false);
        var camera = new[] { Picture("PL38f-camera-1.jpg", 591), Picture("PL38f-camera-2.jpg", 592) };
        var others = new[] { Picture("PL38f-whatsapp.jpg", 593), Picture("PL38f-screenshot.jpg", 594) };
        var pushed = new List<string>();
        try
        {
            if (!await OpenBackupTabFreshAsync("B12"))
            {
                return;
            }

            await BackupCommandAsync("choice everything", quiet: true);
            await PushChoiceFileAsync(others[0], ChoiceWhatsAppFolder, pushed);
            await PushChoiceFileAsync(others[1], ChoiceScreenshotFolder, pushed);
            await Task.Delay(3000, _token);
            await BackupCommandAsync("choice-note", quiet: true); // the note of an updated phone, shown again
            if (!await OpenBackupTabFreshAsync("B12") || !await d.WaitAsync("backup-choice", 30))
            {
                run.Check(false, "B12. The card \"What to back up\" is on the Backup tab");
                return;
            }

            run.Check(await ChoiceIsAsync("everything"), "B12. \"Everything\" is chosen at the start of the step");
            run.Check(await d.WaitAsync("backup-choice-new", 15), "B12. The note \"New: choose what to back up\" is shown");

            // Cancel by the Back key changes nothing.
            var question = await AskChoiceOnPhoneAsync("camera");
            run.Note($"B12. The question: \"{question}\"");
            run.Check(question is not null && question.Contains("your phone's camera folder", StringComparison.Ordinal) && question.Contains("Nothing is deleted from your server or your phone.", StringComparison.Ordinal),
                "B12. A tap on \"Camera only\" asks first; the question names the camera folder and says nothing is deleted");
            await d.ShotAsync("B12-question-camera-only");
            await d.BackAsync();
            run.Check(await WaitGoneAsync("confirm-dialog") && await ChoiceIsAsync("everything") && await d.RelativeAddressAsync() == "backup",
                "B12. Back closes the question; \"Everything\" is still chosen");

            run.Check(await AskChoiceOnPhoneAsync("camera") is not null, "B12. The question comes again");
            await SayYesAndWaitForTheCheckAsync();
            run.Check(await ChoiceIsAsync("camera"), "B12. \"Camera only\" is chosen");
            run.Check(await WaitGoneAsync("backup-choice-new"), "B12. The note is gone: it says the phone still backs up everything");
            run.Check(!await d.ExistsAsync("backup-stop"), "B12. No backup started by itself");
            var warning = await AttributeOfAsync("backup-card", "data-no-camera-photos") == "true";
            if (warning)
            {
                var headline = await TextOfAsync("backup-headline");
                var detail = await TextOfAsync("backup-detail");
                run.Check(headline == "No camera photos found" && detail?.Contains("choose \"Everything\"", StringComparison.Ordinal) == true,
                    $"B12. With no camera photo the card warns and names \"Everything\", not \"Backup complete\" (\"{headline}\")");
                await d.ShotAsync("B12-no-camera-photos");
            }
            else
            {
                run.Note("B12. This phone has photos of its own in the camera folder, so the warning cannot be checked here (check 3.R and the tests do)");
            }

            foreach (var file in camera)
            {
                await PushChoiceFileAsync(file, ChoiceCameraFolder, pushed);
            }

            await Task.Delay(3000, _token);
            await OpenBackupTabFreshAsync("B12");
            run.Check(await d.WaitAsync("backup-not-backed-up", 30), "B12. A line says what is not backed up");
            var line = await TextOfAsync("backup-not-backed-up") ?? "";
            run.Note($"B12. {line}");
            run.Check(line.StartsWith("Not backed up: ", StringComparison.Ordinal) && !line.Contains(".jpg", StringComparison.Ordinal), "B12. It names albums and counts, no file names");
            await d.ShotAsync("B12-camera-only");

            var before = ServerFingerprints();
            _proxy!.MaxBytesPerSecondToServer = 40 * 1024;
            run.Check(await WaitStartEnabledAsync(), "B12. \"Backup now\" can be tapped");
            await d.TapAsync("[data-testid=backup-start]");
            run.Check(await d.WaitAsync("backup-stop", 30), "B12. The camera backup runs");
            run.Check(await AttributeOfAsync("backup-choice", "data-locked") == "true" && await d.ExistsAsync("backup-choice-locked"), "B12. While it runs the choice is locked and the card says why");
            await d.ShotAsync("B12-locked-while-running");
            _proxy.MaxBytesPerSecondToServer = 0;
            run.Check(await WaitRunCompleteAsync(180), "B12. It ends as \"Backup complete\"");

            var afterCamera = ServerFingerprints();
            run.Check(camera.All(f => afterCamera.Contains(f.Sha)), "B12. The two camera files are on the server");
            run.Check(!others.Any(f => afterCamera.Contains(f.Sha)), "B12. The WhatsApp and screenshot files are NOT on the server");
            run.Check(before.IsSubsetOf(afterCamera), "B12. The server lost no file");

            question = await AskChoiceOnPhoneAsync("everything");
            run.Note($"B12. The question: \"{question}\"");
            run.Check(question?.Contains("This adds ", StringComparison.Ordinal) == true, "B12. \"Everything\" asks first and says how much it adds");
            await d.ShotAsync("B12-question-everything");
            await SayYesAndWaitForTheCheckAsync();
            run.Check(!await d.ExistsAsync("backup-stop"), "B12. No backup started by itself");
            run.Check((await TextOfAsync("backup-headline"))?.Contains("not backed up yet", StringComparison.Ordinal) == true, "B12. The card shows what waits now, not the old \"Backup complete\"");

            run.Check(await WaitStartEnabledAsync(), "B12. \"Backup now\" can be tapped");
            await d.TapAsync("[data-testid=backup-start]");
            run.Check(await WaitRunCompleteAsync(180), "B12. It ends as \"Backup complete\"");
            var afterAll = ServerFingerprints();
            run.Check(others.All(f => afterAll.Contains(f.Sha)), "B12. Now the WhatsApp and screenshot files are on the server");
            run.Check(afterCamera.IsSubsetOf(afterAll), "B12. The server lost no file");
            run.Note(string.Create(CultureInfo.InvariantCulture, $"B12. Files on the server: {before.Count} before, {afterCamera.Count} after camera only, {afterAll.Count} after everything"));
        }
        finally
        {
            // Only the files this step pushed; other files of these folders are the phone's own.
            foreach (var path in pushed)
            {
                await _adb.RunAsync(["shell", $"rm -f '{path}'"], CancellationToken.None);
                await _adb.RunAsync(["shell", "am", "broadcast", "-a", "android.intent.action.MEDIA_SCANNER_SCAN_FILE", "-d", $"file://{path}"], CancellationToken.None);
            }
        }
    }
}
