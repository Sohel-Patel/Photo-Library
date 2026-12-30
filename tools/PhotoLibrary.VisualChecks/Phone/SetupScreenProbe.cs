using Microsoft.Playwright;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>What the person sees of the "Set up backup" page without scrolling it themselves (checks 3.8 and 3.R; read-only).</summary>
/// <param name="ChoiceShown">The card "What to back up" is on the page.</param>
/// <param name="CameraOnlyChosen">"Camera only" is the chosen one on that card.</param>
/// <param name="ChoiceInView">The card's top is on the screen, in its upper part.</param>
/// <param name="FirstButtonInView">The page is not scrolled and its first permission button is wholly on the screen.</param>
public sealed record SetupSight(bool ChoiceShown, bool CameraOnlyChosen, bool ChoiceInView, bool FirstButtonInView);

public static class SetupScreenProbe
{
    private const string Script = """
        () => {
          const card = document.querySelector('[data-testid=backup-choice]');
          const top = card ? card.getBoundingClientRect().top : -1;
          const button = document.querySelector('[data-testid^=setup-button-]');
          const box = button ? button.getBoundingClientRect() : null;
          return [
            !!card,
            document.querySelector('[data-testid=backup-choice-camera]')?.checked === true,
            !!card && top >= -1 && top < window.innerHeight * 0.6,
            !!box && window.scrollY < 1 && box.top >= 0 && box.bottom <= window.innerHeight
          ];
        }
        """;

    public static async Task<SetupSight> ReadAsync(IPage page)
    {
        var seen = await page.EvaluateAsync<bool[]>(Script);
        return new SetupSight(seen[0], seen[1], seen[2], seen[3]);
    }
}
