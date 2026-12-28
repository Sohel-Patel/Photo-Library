using Microsoft.Extensions.Options;

namespace PhotoLibrary.Core.Configuration;

/// <summary>Checks the "Auth" settings when the server starts, like <see cref="PhotoLibraryOptionsValidator"/>.</summary>
public sealed class AuthOptionsValidator : IValidateOptions<AuthOptions>
{
    /// <summary>The longest allowed password. Matches the limit in the API requests.</summary>
    public const int MaxPasswordLength = 128;

    public ValidateOptionsResult Validate(string? name, AuthOptions options)
    {
        var errors = new List<string>();

        // An access token cannot be revoked, so it must stay short.
        if (options.AccessTokenMinutes is < 1 or > 1440)
        {
            errors.Add($"Auth:AccessTokenMinutes must be between 1 and 1440 (one day), but it is {options.AccessTokenMinutes}.");
        }

        if (options.RefreshTokenDays is < 1 or > 3650)
        {
            errors.Add($"Auth:RefreshTokenDays must be between 1 and 3650, but it is {options.RefreshTokenDays}.");
        }

        if (options.MaxFailedLogins < 1)
        {
            errors.Add($"Auth:MaxFailedLogins must be 1 or more, but it is {options.MaxFailedLogins}.");
        }

        if (options.LockoutMinutes < 1)
        {
            errors.Add($"Auth:LockoutMinutes must be 1 or more, but it is {options.LockoutMinutes}.");
        }

        if (options.MinPasswordLength is < 6 or > MaxPasswordLength)
        {
            errors.Add($"Auth:MinPasswordLength must be between 6 and {MaxPasswordLength}, but it is {options.MinPasswordLength}.");
        }

        if (options.ThumbnailUrlHours < 1)
        {
            errors.Add($"Auth:ThumbnailUrlHours must be 1 or more, but it is {options.ThumbnailUrlHours}.");
        }

        if (options.OriginalUrlHours < 1)
        {
            errors.Add($"Auth:OriginalUrlHours must be 1 or more, but it is {options.OriginalUrlHours}.");
        }

        if (options.PairingCodeMinutes is < 1 or > 60)
        {
            errors.Add($"Auth:PairingCodeMinutes must be between 1 and 60, but it is {options.PairingCodeMinutes}.");
        }

        if (options.PairAttemptsPerMinute is < 1 or > 10000)
        {
            errors.Add($"Auth:PairAttemptsPerMinute must be between 1 and 10000, but it is {options.PairAttemptsPerMinute}.");
        }

        if (options.LoginAttemptsPerMinute is < 1 or > 10000)
        {
            errors.Add($"Auth:LoginAttemptsPerMinute must be between 1 and 10000, but it is {options.LoginAttemptsPerMinute}.");
        }

        if (options.InviteMinutes is < 5 or > 10080)
        {
            errors.Add($"Auth:InviteMinutes must be between 5 and 10080 (7 days), but it is {options.InviteMinutes}.");
        }

        if (options.InviteAttemptsPerMinute is < 1 or > 10000)
        {
            errors.Add($"Auth:InviteAttemptsPerMinute must be between 1 and 10000, but it is {options.InviteAttemptsPerMinute}.");
        }

        if (options.ProofAttemptsPerMinute is < 1 or > 10000)
        {
            errors.Add($"Auth:ProofAttemptsPerMinute must be between 1 and 10000, but it is {options.ProofAttemptsPerMinute}.");
        }

        if (options.RecoveryAttemptsPerMinute is < 1 or > 100)
        {
            errors.Add($"Auth:RecoveryAttemptsPerMinute must be between 1 and 100, but it is {options.RecoveryAttemptsPerMinute}.");
        }

        if (options.AccountGateRefreshSeconds is < 1 or > 3600)
        {
            errors.Add($"Auth:AccountGateRefreshSeconds must be between 1 and 3600, but it is {options.AccountGateRefreshSeconds}.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
