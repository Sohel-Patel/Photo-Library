using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Connect;

/// <summary>
/// The rules of the phone's "Create your account" screen (task 4.6g), in plain C# so they are tested without a phone. The person types
/// a name and a password twice. Mistakes the app can see itself are said before anything is sent; the server judges the name (length,
/// letters, taken, too close to another name) and the password (length) and its words are shown at the right field. The password is
/// never kept after a call and never written into a sentence.
/// </summary>
public sealed class CreateAccountState(PhoneInvite invite, string deviceName)
{
    public event Action? Changed;

    public string UserName { get; set; } = "";

    public string Password { get; set; } = "";

    public string RepeatPassword { get; set; } = "";

    public bool Busy { get; private set; }

    /// <summary>The account was made and the phone is logged in: go to Photos.</summary>
    public bool Done { get; private set; }

    public string? NameError { get; private set; }

    public string? PasswordError { get; private set; }

    /// <summary>A problem that belongs to no field (the server cannot be reached, too many tries, a server error).</summary>
    public string? GeneralError { get; private set; }

    /// <summary>The server refused the invite itself (used, expired, cancelled): calm words, and the only way on is a new invite.</summary>
    public string? InviteProblem { get; private set; }

    public string ServerName => invite.ServerName ?? "your server";

    public int MinPasswordLength => invite.MinPasswordLength;

    /// <summary>The line under the password box, for example "At least 8 characters."</summary>
    public string PasswordHint => MinPasswordLength > 0 ? $"At least {MinPasswordLength} characters." : "";

    public async Task SubmitAsync(CancellationToken cancellationToken)
    {
        if (Busy || Done || InviteProblem is not null)
        {
            return;
        }

        NameError = null;
        PasswordError = null;
        GeneralError = null;

        if (string.IsNullOrWhiteSpace(UserName))
        {
            NameError = InviteTexts.NameEmpty;
        }

        if (Password.Length == 0)
        {
            PasswordError = InviteTexts.PasswordEmpty;
        }
        else if (!string.Equals(Password, RepeatPassword, StringComparison.Ordinal))
        {
            PasswordError = InviteTexts.PasswordsDiffer;
        }
        else if (MinPasswordLength > 0 && Password.Length < MinPasswordLength)
        {
            PasswordError = $"The password must be at least {MinPasswordLength} characters.";
        }

        if (NameError is not null || PasswordError is not null)
        {
            Raise();
            return;
        }

        Busy = true;
        Raise();
        try
        {
            var result = await invite.CreateAsync(UserName, Password, deviceName, cancellationToken);
            switch (result.Problem)
            {
                case Auth.InviteProblem.None:
                    Done = true;
                    break;
                case Auth.InviteProblem.Refused:
                    InviteProblem = result.Message;
                    break;
                case Auth.InviteProblem.BadFields:
                    NameError = result.NameError;
                    PasswordError = result.PasswordError;
                    GeneralError = result.NameError is null && result.PasswordError is null ? result.Message : null;
                    break;
                default:
                    GeneralError = result.Message;
                    break;
            }
        }
        finally
        {
            Password = ""; // do not keep the password in memory longer than needed
            RepeatPassword = "";
            Busy = false;
            Raise();
        }
    }

    private void Raise() => Changed?.Invoke();
}
