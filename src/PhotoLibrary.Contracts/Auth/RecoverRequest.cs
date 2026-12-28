using System.ComponentModel.DataAnnotations;

namespace PhotoLibrary.Contracts.Auth;

/// <summary>
/// Body of <c>POST /api/v1/auth/recover</c> (task 4.10): the admin forgot the password and has the recovery code.
/// No login is needed: the code is the proof.
/// </summary>
public sealed class RecoverRequest
{
    [Required, MaxLength(SetupRequest.MaxUserNameLength)]
    public string UserName { get; init; } = "";

    /// <summary>The code as the person typed it: case, spaces and dashes do not matter.</summary>
    [Required, MaxLength(64)]
    public string RecoveryCode { get; init; } = "";

    [Required, MaxLength(SetupRequest.MaxPasswordLength)]
    public string NewPassword { get; init; } = "";
}

/// <summary>The answer of a recovery: the NEW recovery code, shown once (the old one stopped working).</summary>
public sealed record RecoverResponse(string NewRecoveryCode);

/// <summary>The answer of <c>POST /api/v1/setup</c> (201): the admin's first recovery code, shown once by the wizard.</summary>
public sealed record SetupResponse(string RecoveryCode);

/// <summary>The words of the recovery answers, shared by the server and the pages.</summary>
public static class RecoveryTexts
{
    /// <summary>One answer for an unknown user name, a member, an admin without a code, a wrong code and a locked recovery.</summary>
    public const string NotRight = "The user name or the recovery code is not right.";
}
