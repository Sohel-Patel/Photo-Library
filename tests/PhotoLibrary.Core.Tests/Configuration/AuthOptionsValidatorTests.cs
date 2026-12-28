using PhotoLibrary.Core.Configuration;

namespace PhotoLibrary.Core.Tests.Configuration;

public class AuthOptionsValidatorTests
{
    private static readonly AuthOptionsValidator Validator = new();

    private static AuthOptions ValidOptions() => new()
    {
        AccessTokenMinutes = 15,
        RefreshTokenDays = 90,
        MaxFailedLogins = 5,
        LockoutMinutes = 15,
        MinPasswordLength = 8,
        ThumbnailUrlHours = 168,
        OriginalUrlHours = 6,
        PairingCodeMinutes = 10,
        PairAttemptsPerMinute = 10,
        LoginAttemptsPerMinute = 20,
        InviteMinutes = 60,
        InviteAttemptsPerMinute = 10,
        ProofAttemptsPerMinute = 20,
        RecoveryAttemptsPerMinute = 5,
        AccountGateRefreshSeconds = 30,
    };

    [Fact]
    public void Valid_options_pass()
    {
        Assert.True(Validator.Validate(null, ValidOptions()).Succeeded);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1441)] // more than one day
    public void Access_token_time_out_of_range_fails(int minutes)
    {
        var options = ValidOptions();
        options.AccessTokenMinutes = minutes;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Auth:AccessTokenMinutes", result.FailureMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3651)]
    public void Refresh_token_time_out_of_range_fails(int days)
    {
        var options = ValidOptions();
        options.RefreshTokenDays = days;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Auth:RefreshTokenDays", result.FailureMessage);
    }

    [Fact]
    public void Zero_allowed_failed_logins_fails()
    {
        var options = ValidOptions();
        options.MaxFailedLogins = 0;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Auth:MaxFailedLogins", result.FailureMessage);
    }

    [Fact]
    public void Zero_lockout_time_fails()
    {
        var options = ValidOptions();
        options.LockoutMinutes = 0;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Auth:LockoutMinutes", result.FailureMessage);
    }

    [Theory]
    [InlineData(5)]   // too weak
    [InlineData(129)] // longer than the API allows
    public void Password_length_out_of_range_fails(int length)
    {
        var options = ValidOptions();
        options.MinPasswordLength = length;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Auth:MinPasswordLength", result.FailureMessage);
    }

    [Fact]
    public void ThumbnailUrlHours_below_1_is_an_error()
    {
        var options = ValidOptions();
        options.ThumbnailUrlHours = 0;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Auth:ThumbnailUrlHours", result.FailureMessage);
    }

    [Fact]
    public void OriginalUrlHours_below_1_is_an_error()
    {
        var options = ValidOptions();
        options.OriginalUrlHours = 0;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Auth:OriginalUrlHours", result.FailureMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(61)] // more than an hour: too long for a login without a password
    public void Pairing_code_time_out_of_range_is_an_error(int minutes)
    {
        var options = ValidOptions();
        options.PairingCodeMinutes = minutes;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Auth:PairingCodeMinutes", result.FailureMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10001)]
    public void Pair_attempts_per_minute_out_of_range_is_an_error(int attempts)
    {
        var options = ValidOptions();
        options.PairAttemptsPerMinute = attempts;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Auth:PairAttemptsPerMinute", result.FailureMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10001)]
    public void Login_attempts_per_minute_out_of_range_is_an_error(int attempts)
    {
        var options = ValidOptions();
        options.LoginAttemptsPerMinute = attempts;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Auth:LoginAttemptsPerMinute", result.FailureMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10001)]
    public void Proof_attempts_per_minute_out_of_range_is_an_error(int attempts)
    {
        var options = ValidOptions();
        options.ProofAttemptsPerMinute = attempts;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Auth:ProofAttemptsPerMinute", result.FailureMessage);
    }

    [Fact]
    public void All_problems_are_reported_together()
    {
        var result = Validator.Validate(null, new AuthOptions()); // everything is 0

        Assert.Equal(15, result.Failures!.Count());
    }

    [Theory]
    [InlineData(4)]
    [InlineData(10081)] // more than 7 days
    public void InviteSettings_Validator_RefusesInviteMinutesOutOfRange(int minutes)
    {
        var options = ValidOptions();
        options.InviteMinutes = minutes;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Auth:InviteMinutes", result.FailureMessage);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(60)]
    [InlineData(10080)]
    public void InviteSettings_Validator_AcceptsInviteMinutesInRange(int minutes)
    {
        var options = ValidOptions();
        options.InviteMinutes = minutes;

        Assert.True(Validator.Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10001)]
    public void InviteSettings_Validator_RefusesInviteAttemptsOutOfRange(int attempts)
    {
        var options = ValidOptions();
        options.InviteAttemptsPerMinute = attempts;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Auth:InviteAttemptsPerMinute", result.FailureMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void RecoveryAttemptsPerMinute_OutOfRange_IsAnError(int attempts)
    {
        var options = ValidOptions();
        options.RecoveryAttemptsPerMinute = attempts;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Auth:RecoveryAttemptsPerMinute", result.FailureMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3601)]
    public void AccountGateRefreshSeconds_OutOfRange_IsAnError(int seconds)
    {
        var options = ValidOptions();
        options.AccountGateRefreshSeconds = seconds;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Auth:AccountGateRefreshSeconds", result.FailureMessage);
    }
}
