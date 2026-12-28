using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

// Check 3.R, the screens of selecting many photos (task 5.1h).
public sealed partial class ScreenFitCheck
{
    /// <summary>
    /// The selection bar with the month titles as checkboxes, and the message with Undo. <paramref name="full"/> = also the sentence about the limit, the
    /// end of the page and the question. Everything that is deleted is brought back.
    /// </summary>
    private async Task SelectionScreensAsync(bool full)
    {
        if (!await ReachAsync("selection-bar", () => SelectFirstPhotoAsync()))
        {
            return;
        }

        await MeasureAsync("selection-bar");
        if (full)
        {
            if (await ReachAsync("selection-limit", async () =>
            {
                var count = await SelectionScreens.SelectUpToTheLimitAsync(_d.Page);
                var note = await _d.Page.EvaluateAsync<string>("() => document.querySelector('[data-testid=selection-note]')?.textContent ?? ''");
                return count == "51 selected" && (!_library!.HasVideo || note.Length > 0)
                    ? true
                    : throw new VisualCheckException($"the bar says \"{count}\" and \"{note}\"");
            }))
            {
                await MeasureAsync("selection-limit");
                await PageProbeScript.ScrollToEndAsync(_d.Page);
                await WaitPicturesAsync();
                await MeasureAsync("selection-end");
                if (await ReachAsync("question-move-many", async () =>
                {
                    await _d.TapAsync("[data-testid=selection-delete]");
                    return await _d.WaitAsync("confirm-dialog", 8);
                }))
                {
                    await MeasureAsync("question-move-many");
                    await CancelQuestionAsync("question-move-many-cancel");
                }
            }

            await ReachAsync("selection-cancel", async () =>
            {
                await _d.TapAsync("[data-testid=selection-cancel]");
                return await _d.WaitConditionAsync("document.querySelector('[data-testid=selection-bar]') === null", TimeSpan.FromSeconds(8));
            });
            if (!await ReachAsync("selection-again", () => SelectFirstPhotoAsync()))
            {
                return;
            }
        }

        var photo = Guid.Parse(await _d.Page.EvaluateAsync<string>("() => document.querySelector('.cell.selected').dataset.asset"));
        var back = false;
        if (await ReachAsync("undo-message", async () =>
        {
            await _d.TapAsync("[data-testid=selection-delete]");
            if (!await _d.WaitAsync("undo-button", 8))
            {
                return false;
            }

            await SelectionScreens.HoldMessageAsync(_d.Page);
            return true;
        }))
        {
            await MeasureAsync("undo-message");
            back = await ReachAsync("undo-done", async () =>
            {
                await _d.TapAsync("[data-testid=undo-button]");
                return await _d.WaitConditionAsync("document.querySelector('[data-testid=undo-text]')?.textContent === '1 item is back.'", TimeSpan.FromSeconds(8));
            });
        }

        if (!back)
        {
            await _library!.Api.RestoreAsync(photo, _token); // the other screens need the whole library
        }

        // Another tab and back: the message is gone, the page is new.
        await ReachAsync("photos-after-selection", async () => await _d.OpenTabAsync("settings") && await _d.OpenTabAsync("photos")
            && await _d.WaitConditionAsync("document.querySelectorAll('[data-asset]').length > 0 && !document.querySelector('[data-testid=undo-message]')", TimeSpan.FromSeconds(20)));
    }

    private async Task<bool> SelectFirstPhotoAsync()
    {
        await _d.OpenTabAsync("photos");
        await PageProbeScript.ScrollToTopAsync(_d.Page);
        await _d.TapAsync("[data-testid=select-button]");
        if (!await _d.WaitAsync("selection-bar", 8))
        {
            return false;
        }

        await _d.TapAsync("[data-asset]");
        return await _d.WaitConditionAsync("document.querySelector('[data-testid=selection-count]')?.textContent === '1 selected'", TimeSpan.FromSeconds(8));
    }
}
