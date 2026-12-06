using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Assets;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 2.1d: the signed file links work without a login, and a changed link is refused.
/// Needs at least one photo with ThumbStatus "Ready" and one video on the server.
/// </summary>
public sealed class SignedLinksCheck : IVisualCheck
{
    public string Name => "2.1d";

    public string Description => "Signed file links: small/preview/original without login, changed links give 403, a video plays and seeks";

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        var (photo, month, video) = await FindPhotoAndVideoAsync(
            api ?? throw new InvalidOperationException("This check needs the dev login."), cancellationToken);
        run.Check(photo is not null, "A photo with ready thumbnails was found");
        run.Check(video is not null, "A video was found");
        if (photo is null || video is null)
        {
            return;
        }

        run.Note($"photo: {photo.OriginalFileName} ({month}, {photo.Width}x{photo.Height}); video: {video.OriginalFileName}");
        var small = run.Url(photo.Urls.Small!);
        var preview = run.Url(photo.Urls.Preview!);
        var original = run.Url(photo.Urls.Original);
        var videoUrl = run.Url(video.Urls.Original);

        // 1. Small and preview without a login: both images show.
        var page = await run.NewPageAsync();
        var smallWidth = await OpenImageAsync(run, page, small, "small", "1-small.png");
        var previewWidth = await OpenImageAsync(run, page, preview, "preview", "2-preview.png");
        run.Check(previewWidth > smallWidth, $"The preview is bigger than the small thumbnail ({previewWidth} > {smallWidth} px wide)");

        // 2. The original: a download with the original file name, and Range requests work (videos need them).
        await CheckOriginalAsync(run, original, photo.OriginalFileName, cancellationToken);

        // 3. Changed links are refused.
        run.ExpectErrorAnswer("/small?", 403);
        run.ExpectErrorAnswer("/original?", 403);
        var changedSig = await page.GotoAsync(LinkTricks.ChangeOneSignatureLetter(small));
        run.Check(changedSig?.Status == 403, $"One changed letter in sig gives 403 (got {changedSig?.Status})");
        var text = await page.InnerTextAsync("body");
        run.Check(text.Contains("This link is wrong or has expired", StringComparison.Ordinal), "The 403 answer says the link is wrong or has expired");
        await run.ScreenshotAsync(page, "3-small-sig-changed-403.png");

        var changedKind = await page.GotoAsync(LinkTricks.ChangeKind(small, "small", "original"));
        run.Check(changedKind?.Status == 403, $"Changing 'small' to 'original' in a link gives 403 (got {changedKind?.Status})");
        await run.ScreenshotAsync(page, "4-small-to-original-403.png");

        // 4. A test page with an img and a video tag: the image shows, the video plays and can jump to the middle.
        await CheckVideoPageAsync(run, page, small, videoUrl, cancellationToken);

        run.CheckBrowserErrors();
    }

    private static async Task<(AssetSummary? Photo, string? Month, AssetSummary? Video)> FindPhotoAndVideoAsync(
        DevApi api, CancellationToken cancellationToken)
    {
        AssetSummary? photo = null, video = null;
        string? photoMonth = null;
        foreach (var month in await api.GetMonthsAsync(cancellationToken))
        {
            foreach (var asset in await api.GetMonthAsync(month, cancellationToken))
            {
                if (photo is null && asset.Type == "Photo" && asset.ThumbStatus == "Ready")
                {
                    (photo, photoMonth) = (asset, month);
                }

                if (video is null && asset.Type == "Video")
                {
                    video = asset;
                }
            }

            if (photo is not null && video is not null)
            {
                break;
            }
        }

        return (photo, photoMonth, video);
    }

    /// <summary>Opens an image link, checks it shows, and returns its width in pixels (0 if it did not load).</summary>
    private static async Task<int> OpenImageAsync(CheckRun run, IPage page, string url, string name, string screenshot)
    {
        var response = await page.GotoAsync(url);
        var type = response is null ? null : await response.HeaderValueAsync("content-type");
        run.Check(response?.Status == 200 && type == "image/webp", $"The {name} link opens without a login (got {response?.Status}, {type})");

        var width = await page.EvaluateAsync<int>("() => document.querySelector('img')?.naturalWidth ?? 0");
        var height = await page.EvaluateAsync<int>("() => document.querySelector('img')?.naturalHeight ?? 0");
        run.Check(width > 0 && height > 0, $"The {name} image shows ({width}x{height})");
        await run.ScreenshotAsync(page, screenshot);
        return width;
    }

    private static async Task CheckOriginalAsync(CheckRun run, string url, string fileName, CancellationToken cancellationToken)
    {
        using var anonymous = new HttpClient(); // no token: the link alone must be enough

        using (var response = await anonymous.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            var disposition = response.Content.Headers.ContentDisposition;
            run.Check(response.StatusCode == HttpStatusCode.OK, $"The original link opens without a login (got {(int)response.StatusCode})");
            run.Check(
                disposition?.DispositionType == "attachment" && disposition.FileName?.Trim('"') == fileName,
                $"The original downloads as '{fileName}' (Content-Disposition: {disposition})");
        }

        using var rangeRequest = new HttpRequestMessage(HttpMethod.Get, url);
        rangeRequest.Headers.Range = new RangeHeaderValue(0, 99);
        using var rangeResponse = await anonymous.SendAsync(rangeRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        run.Check(
            rangeResponse.StatusCode == HttpStatusCode.PartialContent && rangeResponse.Content.Headers.ContentLength == 100,
            $"A Range request for the first 100 bytes gives 206 with 100 bytes (got {(int)rangeResponse.StatusCode}, {rangeResponse.Content.Headers.ContentLength} bytes)");
    }

    private static async Task CheckVideoPageAsync(CheckRun run, IPage page, string imageUrl, string videoUrl, CancellationToken cancellationToken)
    {
        var html = $"""
            <!DOCTYPE html>
            <html><body style="font-family: sans-serif">
            <h3>2.1d test page</h3>
            <img id="i" src="{WebUtility.HtmlEncode(imageUrl)}" style="height: 200px"><br>
            <video id="v" src="{WebUtility.HtmlEncode(videoUrl)}" controls muted style="height: 420px"></video>
            <p id="s"></p>
            </body></html>
            """;
        await page.GotoAsync(await run.WriteTestPageAsync(html, cancellationToken));

        JsonElement result;
        try
        {
            result = await page.EvaluateAsync<JsonElement>("""
                async () => {
                  const v = document.getElementById('v'), i = document.getElementById('i');
                  const sleep = ms => new Promise(r => setTimeout(r, ms));
                  const wait = ev => new Promise((ok, no) => {
                    v.addEventListener(ev, ok, { once: true });
                    v.addEventListener('error', () => no('video error ' + (v.error && v.error.code)), { once: true });
                  });
                  if (v.readyState < 1) await wait('loadedmetadata');
                  if (!i.complete) await new Promise(r => i.addEventListener('load', r, { once: true }));
                  await v.play();
                  await sleep(1500);
                  const playedTo = v.currentTime;
                  const middle = v.duration / 2;
                  v.currentTime = middle;
                  await wait('seeked');
                  const afterSeek = v.currentTime;
                  await sleep(1000);
                  const r = { imageWidth: i.naturalWidth, duration: v.duration, playedTo, middle, afterSeek,
                              later: v.currentTime, paused: v.paused };
                  document.getElementById('s').textContent =
                    `video ${v.duration.toFixed(1)} s; played to ${playedTo.toFixed(2)} s; jumped to ${afterSeek.toFixed(2)} s ` +
                    `(middle ${middle.toFixed(2)} s); one second later at ${v.currentTime.toFixed(2)} s; paused=${v.paused}`;
                  return r;
                }
                """);
        }
        catch (PlaywrightException ex)
        {
            run.Check(false, $"The video on the test page plays ({ex.Message.Split('\n')[0]})");
            await run.ScreenshotAsync(page, "5-test-page-video-middle.png");
            return;
        }

        var duration = result.GetProperty("duration").GetDouble();
        var playedTo = result.GetProperty("playedTo").GetDouble();
        var middle = result.GetProperty("middle").GetDouble();
        var afterSeek = result.GetProperty("afterSeek").GetDouble();
        var later = result.GetProperty("later").GetDouble();

        run.Check(result.GetProperty("imageWidth").GetInt32() > 0, "The image on the test page shows");
        run.Check(playedTo > 0.3, $"The video plays (after 1.5 s it is at {playedTo:0.00} s of {duration:0.0} s)");
        run.Check(Math.Abs(afterSeek - middle) < 0.5, $"The video jumps to the middle ({afterSeek:0.00} s, middle is {middle:0.00} s)");
        run.Check(later > afterSeek && !result.GetProperty("paused").GetBoolean(), $"The video keeps playing after the jump (now at {later:0.00} s)");
        await run.ScreenshotAsync(page, "5-test-page-video-middle.png");
    }
}
