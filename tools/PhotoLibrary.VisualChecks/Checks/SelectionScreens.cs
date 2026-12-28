using Microsoft.Playwright;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>What checks 3.R and 3.R-web do in the same way to reach the screens of selecting many photos (task 5.1h).</summary>
public static class SelectionScreens
{
    /// <summary>
    /// Presses the titles of months until the limit is reached and the bar says so (or no month is left): first the tall month, then the smallest ones.
    /// That comes to exactly 51 also after the backup screens of check 3.R put the phone's own photos into the library. Gives back what the bar says.
    /// </summary>
    public static Task<string> SelectUpToTheLimitAsync(IPage page) => page.EvaluateAsync<string>(
        """
        async tall => {
            const text = id => document.querySelector(`[data-testid=${id}]`)?.textContent ?? '';
            const full = () => text('selection-note').includes('up to');
            const size = title => title.closest('[data-month]').dataset.month === tall ? 0 : parseInt(title.querySelector('[data-testid=month-count]').textContent.replace(/\D/g, ''));
            for (const title of [...document.querySelectorAll('[data-testid=month-select]')].sort((a, b) => size(a) - size(b))) {
                if (title.getAttribute('aria-checked') === 'true') continue;
                if (full()) break;
                const before = text('selection-count');
                title.click();
                for (let i = 0; i < 300 && (text('selection-note') === 'Selecting…' || (text('selection-count') === before && !full())); i++) {
                    await new Promise(r => setTimeout(r, 50));
                }
            }
            return text('selection-count');
        }
        """, ScreenFitLibrary.TallMonthKey);

    /// <summary>The message with Undo goes away after 10 seconds: as if the mouse were on it, its time stands still while the screen is measured.</summary>
    /// <remarks>The script of the message starts a moment after the message is drawn (slower on a phone); it moves the focus to Undo then. Before that nobody listens.</remarks>
    public static async Task HoldMessageAsync(IPage page)
    {
        await page.WaitForFunctionAsync("() => document.activeElement?.dataset?.testid === 'undo-button'", null, new PageWaitForFunctionOptions { Timeout = 8000 });
        await page.EvaluateAsync("() => document.querySelector('[data-testid=undo-message]').dispatchEvent(new PointerEvent('pointerenter', { pointerType: 'mouse' }))");
    }
}
