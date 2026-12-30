using PhotoLibrary.Contracts.Admin.Users;

namespace PhotoLibrary.UI.Admin;

/// <summary>
/// The red lines about the security of the server on the Users and the Report page (task 5.4g). Only "This server has a new security key"
/// can be closed; it comes back only when the key changes again. The others go away when their cause is gone.
/// </summary>
public sealed class SecurityWarningsState(AdminClient client)
{
    public const string CloseText = "Close. I will connect every phone again";

    public IReadOnlyList<string> Warnings { get; private set; } = [];

    /// <summary>The one of <see cref="Warnings"/> that has the button, or null.</summary>
    public string? NewKeyWarning { get; private set; }

    public bool Busy { get; private set; }

    public string? Error { get; private set; }

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (await client.GetOverviewAsync(cancellationToken) is { Ok: true, Value: { } overview })
        {
            Show(overview);
        }
    }

    public async Task CloseNewKeyWarningAsync(CancellationToken cancellationToken)
    {
        if (Busy || NewKeyWarning is null)
        {
            return;
        }

        Busy = true;
        var outcome = await client.CloseNewKeyWarningAsync(cancellationToken);
        Error = outcome.Ok ? null : outcome.Message ?? "That did not work.";
        await LoadAsync(cancellationToken); // the server decides what is still shown
        Busy = false;
    }

    private void Show(AdminOverviewResponse overview)
    {
        Warnings = overview.Warnings ?? [];
        NewKeyWarning = overview.NewKeyWarning;
    }
}
