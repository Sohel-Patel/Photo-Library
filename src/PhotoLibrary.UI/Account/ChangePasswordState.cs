namespace PhotoLibrary.UI.Account;

/// <summary>
/// The rules of "Change my password" (<c>/account/password</c>, task 4.6e): the same page for the admin and for every member.
/// The two new passwords must be the same; the server judges the current password and the length. A password is never kept
/// after the call, and never written into a sentence.
/// </summary>
public sealed class ChangePasswordState(PasswordClient client)
{
    public const string DoneText = "Your password is changed. Your other phones and browsers are signed out.";
    public const string NotTheSameText = "The two new passwords are not the same.";

    public event Action? Changed;

    public string CurrentPassword { get; set; } = "";

    public string NewPassword { get; set; } = "";

    public string RepeatPassword { get; set; } = "";

    public bool Busy { get; private set; }

    /// <summary>"Your password is changed..." after a good call, otherwise null.</summary>
    public string? Done { get; private set; }

    public string? CurrentError { get; private set; }

    public string? NewError { get; private set; }

    /// <summary>A problem that belongs to no field (the server cannot be reached).</summary>
    public string? GeneralError { get; private set; }

    public async Task SubmitAsync(CancellationToken cancellationToken)
    {
        if (Busy)
        {
            return;
        }

        Done = null;
        CurrentError = null;
        NewError = null;
        GeneralError = null;

        if (CurrentPassword.Length == 0)
        {
            CurrentError = "Type your current password.";
        }

        if (NewPassword.Length == 0)
        {
            NewError = "Type the new password.";
        }
        else if (!string.Equals(NewPassword, RepeatPassword, StringComparison.Ordinal))
        {
            NewError = NotTheSameText;
        }

        if (CurrentError is not null || NewError is not null)
        {
            Raise();
            return;
        }

        Busy = true;
        Raise();
        try
        {
            var outcome = await client.ChangeAsync(CurrentPassword, NewPassword, cancellationToken);
            if (outcome.Ok)
            {
                CurrentPassword = "";
                NewPassword = "";
                RepeatPassword = "";
                Done = DoneText;
            }
            else
            {
                CurrentError = outcome.ErrorFor("currentPassword");
                NewError = outcome.ErrorFor("newPassword");
                if (CurrentError is null && NewError is null)
                {
                    GeneralError = outcome.Message;
                }
            }
        }
        finally
        {
            Busy = false;
            Raise();
        }
    }

    private void Raise() => Changed?.Invoke();
}
