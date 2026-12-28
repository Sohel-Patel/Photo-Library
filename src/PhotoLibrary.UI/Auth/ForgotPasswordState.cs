namespace PhotoLibrary.UI.Auth;

/// <summary>
/// The rules of the "Forgot password?" page (task 4.10): the admin types the user name, the recovery code and a new password
/// twice. Nothing is sent until the form is sent. After a good answer the page shows the NEW recovery code once, and
/// "Go to login" works only after "I have written the new code down" is ticked (owner's answer Q5).
/// </summary>
public sealed class ForgotPasswordState(RecoveryClient client)
{
    public const string NotTheSameText = "The two new passwords are not the same.";
    public const string DoneText = "Your new admin password is set. Every browser where the admin was logged in is signed out.";

    public event Action? Changed;

    public string UserName { get; set; } = "";

    public string Code { get; set; } = "";

    public string NewPassword { get; set; } = "";

    public string RepeatPassword { get; set; } = "";

    public bool Busy { get; private set; }

    public string? UserNameError { get; private set; }

    public string? CodeError { get; private set; }

    public string? NewError { get; private set; }

    /// <summary>A problem that belongs to no field: a wrong name or code, too many tries, the server cannot be reached.</summary>
    public string? GeneralError { get; private set; }

    /// <summary>The NEW recovery code after a good answer, shown once. Null before.</summary>
    public string? NewCode { get; private set; }

    /// <summary>The box "I have written the new code down".</summary>
    public bool WrittenDown { get; set; }

    public bool CanGoToLogin => NewCode is not null && WrittenDown;

    /// <summary>How many requests were sent (for the tests: nothing is sent before the form is sent).</summary>
    public int Sent { get; private set; }

    public async Task SubmitAsync(CancellationToken cancellationToken)
    {
        if (Busy || NewCode is not null)
        {
            return;
        }

        UserNameError = string.IsNullOrWhiteSpace(UserName) ? "Type the admin user name." : null;
        CodeError = string.IsNullOrWhiteSpace(Code) ? "Type the recovery code." : null;
        NewError = NewPassword.Length == 0 ? "Type the new password."
            : !string.Equals(NewPassword, RepeatPassword, StringComparison.Ordinal) ? NotTheSameText
            : null;
        GeneralError = null;
        if (UserNameError is not null || CodeError is not null || NewError is not null)
        {
            Raise();
            return;
        }

        Busy = true;
        Raise();
        try
        {
            Sent++;
            var outcome = await client.RecoverAsync(UserName.Trim(), Code, NewPassword, cancellationToken);
            if (outcome.Ok && outcome.Value is { } answer)
            {
                NewCode = answer.NewRecoveryCode;
                Code = "";
                NewPassword = "";
                RepeatPassword = "";
            }
            else if (outcome.ErrorFor("newPassword") is { } passwordProblem)
            {
                NewError = passwordProblem;
            }
            else
            {
                GeneralError = outcome.Message;
            }
        }
        finally
        {
            Busy = false;
            Raise();
        }
    }

    /// <summary>The page is left: nothing secret stays in memory.</summary>
    public void Leave()
    {
        Code = "";
        NewPassword = "";
        RepeatPassword = "";
        NewCode = null;
    }

    private void Raise() => Changed?.Invoke();
}
