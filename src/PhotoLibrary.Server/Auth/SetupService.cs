using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Settings;

namespace PhotoLibrary.Server.Auth;

/// <summary>The result of a setup request.</summary>
/// <param name="RecoveryCode">The admin's first recovery code (task 4.10), shown once by the wizard. Only when <paramref name="Created"/>.</param>
public sealed record SetupResult(bool Created, bool AlreadyDone, IDictionary<string, string[]> Errors, string? RecoveryCode = null)
{
    public static SetupResult Success(string recoveryCode) => new(true, false, new Dictionary<string, string[]>(), recoveryCode);
    public static readonly SetupResult SetupAlreadyDone = new(false, true, new Dictionary<string, string[]>());
    public static SetupResult Invalid(IDictionary<string, string[]> errors) => new(false, false, errors);
}

/// <summary>
/// One lock for the whole server. It makes setup requests run one after another,
/// so two requests at the same moment cannot both create an admin.
/// </summary>
public sealed class SetupLock
{
    public SemaphoreSlim Semaphore { get; } = new(1, 1);
}

/// <summary>
/// First-run setup: creates the first account and makes it an Admin, and saves the server name and the optional
/// storage limit. Works only while the server has no accounts at all.
/// </summary>
public sealed class SetupService(
    UserManager<AppUser> userManager,
    RoleManager<IdentityRole<Guid>> roleManager,
    PhotoLibraryDbContext db,
    ServerSettingsService serverSettings,
    IOptions<PhotoLibraryOptions> options,
    SetupLock setupLock,
    TimeProvider time,
    ILogger<SetupService> logger)
{
    public async Task<SetupResult> CreateFirstAdminAsync(SetupRequest request, CancellationToken cancellationToken)
    {
        await setupLock.Semaphore.WaitAsync(cancellationToken);
        try
        {
            if (await userManager.Users.AnyAsync(cancellationToken))
            {
                return SetupResult.SetupAlreadyDone;
            }

            // Check the wizard's other choices first: a bad one must save nothing, not even the account.
            var serverName = ReadServerName(request.ServerName, out var errors);
            CheckStorageLimit(request.MaxStorageGb, errors);
            if (errors.Count > 0)
            {
                return SetupResult.Invalid(errors);
            }

            // A transaction: if any step fails, nothing is saved. Without it, a failed step could
            // leave a user who is not an admin, and setup could never run again.
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            await EnsureRoleExistsAsync(Roles.Admin);
            await EnsureRoleExistsAsync(Roles.User);

            var now = time.GetUtcNow().UtcDateTime;
            var user = new AppUser { UserName = request.UserName.Trim(), CreatedAtUtc = now };
            var recoveryCode = RecoveryCodeService.AssignFirstCode(user, now); // only its hash is saved (task 4.10)
            var created = await userManager.CreateAsync(user, request.Password);
            if (!created.Succeeded)
            {
                return SetupResult.Invalid(ToValidationErrors(created)); // the transaction is rolled back
            }

            ThrowIfFailed(await userManager.AddToRoleAsync(user, Roles.Admin), "add the first user to the Admin role");

            await serverSettings.SetServerNameAsync(serverName, cancellationToken);
            await serverSettings.SetMaxStorageGbAsync(request.MaxStorageGb, cancellationToken);

            await transaction.CommitAsync(cancellationToken);
            logger.LogInformation(
                "Setup done. Admin account '{UserName}' created. Server name: '{ServerName}', storage limit: {StorageLimit}",
                user.UserName, serverName, request.MaxStorageGb is { } gb ? $"{gb} GB" : "none");
            return SetupResult.Success(recoveryCode);
        }
        finally
        {
            setupLock.Semaphore.Release();
        }
    }

    /// <summary>
    /// Not sent (null): the computer's name. Sent: 1 to 50 characters after trimming, and no control characters
    /// (a line break would break the top bar and the log).
    /// </summary>
    private static string ReadServerName(string? requested, out Dictionary<string, string[]> errors)
    {
        errors = [];
        if (requested is null)
        {
            var computerName = Environment.MachineName.Trim();
            if (computerName.Length == 0)
            {
                return AppVersion.ProductName;
            }

            // Linux host names can be longer than a server name may be.
            return computerName.Length <= SetupRequest.MaxServerNameLength
                ? computerName
                : computerName[..SetupRequest.MaxServerNameLength];
        }

        var name = requested.Trim();
        if (name.Length == 0 || name.Length > SetupRequest.MaxServerNameLength || name.Any(char.IsControl))
        {
            errors["serverName"] = [$"Give the server a name of 1 to {SetupRequest.MaxServerNameLength} characters, without line breaks."];
        }

        return name;
    }

    /// <summary>Not sent: no limit. Sent: 1 GB or more, and only when the config file sets no limit of its own.</summary>
    private void CheckStorageLimit(int? requestedGb, Dictionary<string, string[]> errors)
    {
        if (requestedGb is null)
        {
            return;
        }

        if (options.Value.MaxStorageGb is { } fixedGb)
        {
            errors["maxStorageGb"] = [$"The storage limit is set in the config file ({fixedGb} GB). It cannot be changed here."];
        }
        else if (requestedGb < 1)
        {
            errors["maxStorageGb"] = ["The storage limit must be 1 GB or more. Leave it empty for no limit."];
        }
    }

    private async Task EnsureRoleExistsAsync(string role)
    {
        if (!await roleManager.RoleExistsAsync(role))
        {
            ThrowIfFailed(await roleManager.CreateAsync(new IdentityRole<Guid>(role)), $"create the {role} role");
        }
    }

    private static void ThrowIfFailed(IdentityResult result, string action)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Could not {action}: {string.Join(" ", result.Errors.Select(e => e.Description))}");
        }
    }

    /// <summary>
    /// Turns Identity errors (e.g. "Passwords must be at least 8 characters.") into the
    /// field-by-field error list that API clients expect.
    /// </summary>
    private static Dictionary<string, string[]> ToValidationErrors(IdentityResult result) =>
        result.Errors
            .GroupBy(e => e.Code.StartsWith("Password", StringComparison.Ordinal) ? "password" : "userName")
            .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());
}
