// "Set up backup": the card "What to back up" has just come in (BackupSetupPage.razor). The page goes to its top, where the title, the
// intro and the card are. With very big text or a low screen the card would still be far down: then the card itself comes to the top.
export function showChoice(card) {
    window.scrollTo(0, 0);
    if (card && card.getBoundingClientRect().top > window.innerHeight / 3) {
        card.scrollIntoView({ block: "start" });
    }
}
