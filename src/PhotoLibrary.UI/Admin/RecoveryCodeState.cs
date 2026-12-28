using System.Globalization;
using System.Security.Claims;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Admin.Recovery;

namespace PhotoLibrary.UI.Admin;

/// <summary>
/// The "Recovery code" card on the admin's Password page (task 4.10): says whether there is a code, and makes a new one after the
/// current password (Q3). The new code is shown once; leaving the page forgets it.
/// </summary>
public sealed class RecoveryCodeState(AdminClient client)
{
    public const string NoCodeText = "You have no recovery code.";

    public event Action? Changed;

    public RecoveryCodeStatusResponse? Status { get; private set; }

    public bool Loading { get; private set; } = true;

    public string? LoadError { get; private set; }

    /// <summary>True after "Make a new recovery code": the password field is shown. Nothing is sent yet.</summary>
    public bool Asking { get; private set; }

    public string CurrentPassword { get; set; } = "";

    public string? PasswordError { get; private set; }

    public bool Busy { get; private set; }

    /// <summary>The new code, shown once. Null before.</summary>
    public string? NewCode { get; private set; }

    public bool WrittenDown { get; set; }

    /// <summary>"You made your recovery code on 28 December 2026." or <see cref="NoCodeText"/>.</summary>
    public string? StatusText =>
        Status is null ? null
        : Status is { HasCode: true, CreatedAtUtc: { } made } ? $"You made your recovery code on {DateText(made)}."
        : Status.HasCode ? "You have a recovery code."
        : NoCodeText;

    /// <summary>Only the admin has a recovery code, so only the admin sees the card (the Password page itself is for every account).</summary>
    public static bool IsShownFor(ClaimsPrincipal user) => user.IsInRole(Roles.Admin);

    public static string DateText(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        Loading = true;
        Raise();
        var outcome = await client.GetRecoveryCodeStatusAsync(cancellationToken);
        Status = outcome is { Ok: true, Value: { } status } ? status : null;
        LoadError = Status is null ? (outcome.CannotReach ? outcome.Message : "Could not read the recovery code.") : null;
        Loading = false;
        Raise();
    }

    public void Ask()
    {
        Asking = true;
        PasswordError = null;
        NewCode = null;
        WrittenDown = false;
        Raise();
    }

    public void Cancel()
    {
        Asking = false;
        CurrentPassword = "";
        PasswordError = null;
        Raise();
    }

    public async Task SubmitAsync(CancellationToken cancellationToken)
    {
        if (Busy || !Asking)
        {
            return;
        }

        if (CurrentPassword.Length == 0)
        {
            PasswordError = "Type your current password.";
            Raise();
            return;
        }

        Busy = true;
        PasswordError = null;
        Raise();
        try
        {
            var outcome = await client.MakeRecoveryCodeAsync(CurrentPassword, cancellationToken);
            if (outcome is { Ok: true, Value: { } made })
            {
                NewCode = made.Code;
                Asking = false;
                CurrentPassword = "";
                Status = new RecoveryCodeStatusResponse(true, DateTime.UtcNow);
            }
            else
            {
                PasswordError = outcome.ErrorFor("currentPassword") ?? outcome.Message;
            }
        }
        finally
        {
            Busy = false;
            Raise();
        }
    }

    /// <summary>"Done": the code was written down; it is hidden now and never shown again.</summary>
    public void Close()
    {
        if (!WrittenDown)
        {
            return;
        }

        NewCode = null;
        WrittenDown = false;
        Raise();
    }

    /// <summary>The page is left: the code and the password are forgotten.</summary>
    public void Leave()
    {
        NewCode = null;
        CurrentPassword = "";
    }

    private void Raise() => Changed?.Invoke();
}
