using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 4.9f: the message "Your server's security key has changed" in check 3.R, on every pretend phone. The app is started with the same saved login but
/// with ANOTHER saved public key: the library server's real key then does not match, exactly as after a reinstalled server, and the box shows by
/// itself on every tab. <c>PL_CHECK_3R_ONLY_KEY_BOX=1</c> measures only this message (not a full run).
/// </summary>
public sealed partial class ScreenFitCheck
{
    private const string KeyChangedFolder = "pl_keep_key";
    private bool _onlyKeyBox;

    /// <summary>The saved settings with another public key and the note "the key changed". Everything else stays, also the login (it is in another file).</summary>
    public static string WithAnotherKey(string savedSettings, string publicKey)
    {
        var text = Regex.Replace(savedSettings, "(<string name=\"server\\.key\">)[^<]*(</string>)", match => match.Groups[1].Value + publicKey + match.Groups[2].Value);
        return text.Replace("name=\"server.key-changed\" value=\"false\"", "name=\"server.key-changed\" value=\"true\"", StringComparison.Ordinal);
    }

    /// <summary>The app reads the server's key a moment after the login; the kept login must have it.</summary>
    private async Task WaitForSavedKeyAsync()
    {
        var clock = Stopwatch.StartNew();
        var key = "";
        while (string.IsNullOrEmpty(key) && clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            key = FindServerCheck.SavedText(await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c 'cat shared_prefs/*.xml'"], _token), "server.key");
            await Task.Delay(500, _token);
        }

        _run.Check(!string.IsNullOrEmpty(key), "The app saved the server's public key after the login");
    }

    private async Task KeepLoginWithAnotherKeyAsync()
    {
        var file = (await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c 'grep -l server.key-changed {KeepFolder}/*.xml'"], _token)).Trim();
        var saved = await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} cat {file}"], _token);
        using var another = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var changed = Convert.ToBase64String(Encoding.UTF8.GetBytes(WithAnotherKey(saved, Convert.ToBase64String(another.ExportSubjectPublicKeyInfo()))));
        var target = $"{KeyChangedFolder}/{Path.GetFileName(file)}";
        await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c 'rm -rf {KeyChangedFolder}; cp -r {KeepFolder} {KeyChangedFolder}; printf %s {changed} | base64 -d > {target}'"], _token);
    }

    private async Task KeyChangedScreensAsync()
    {
        await _d.CloseViewAsync();
        await PutLoginBackAsync(KeyChangedFolder);
        await _d.StartAppAsync(TimeSpan.FromSeconds(60));
        if (!await ReachAsync("key-changed-photos", async () => await _d.WaitAsync("tab-photos", 40) && await _d.WaitAsync("key-changed-box", 20)))
        {
            return;
        }

        await WaitPicturesAsync();
        await MeasureAsync("key-changed-photos");
        foreach (var tab in new[] { "backup", "trash", "settings" })
        {
            if (await ReachAsync($"key-changed-{tab}", async () => await _d.OpenTabAsync(tab) && await _d.WaitAsync("key-changed-box", 10)))
            {
                await PageProbeScript.ScrollToTopAsync(_d.Page);
                await MeasureAsync($"key-changed-{tab}");
            }
        }

        // Both buttons do what they say, with a real tap.
        await ReachAsync("key-changed-not-now", async () =>
        {
            await _d.TapAsync("[data-testid=key-changed-close]");
            return await _d.WaitConditionAsync("document.querySelector('[data-testid=key-changed-box]') === null", TimeSpan.FromSeconds(8));
        });
        await _d.CloseViewAsync();
        await PutLoginBackAsync(KeyChangedFolder);
        await _d.StartAppAsync(TimeSpan.FromSeconds(60));
        await ReachAsync("key-changed-type-the-address", async () =>
        {
            if (!await _d.WaitAsync("key-changed-type", 40))
            {
                return false;
            }

            await _d.TapAsync("[data-testid=key-changed-type]");
            return await _d.WaitAsync("connect-title", 10);
        });
    }
}
