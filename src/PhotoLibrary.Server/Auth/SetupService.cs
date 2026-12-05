using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.Auth;

/// <summary>The result of a setup request.</summary>
public sealed record SetupResult(bool Created, bool AlreadyDone, IDictionary<string, string[]> Errors)
{
    public static readonly SetupResult Success = new(true, false, new Dictionary<string, string[]>());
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
/// First-run setup: creates the first account and makes it an Admin.
/// Works only while the server has no accounts at all.
/// </summary>
public sealed class SetupService(
    UserManager<AppUser> userManager,
    RoleManager<IdentityRole<Guid>> roleManager,
    PhotoLibraryDbContext db,
    SetupLock setupLock,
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

            // A transaction: if any step fails, nothing is saved. Without it, a failed step could
            // leave a user who is not an admin, and setup could never run again.
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            await EnsureRoleExistsAsync(Roles.Admin);
            await EnsureRoleExistsAsync(Roles.User);

            var user = new AppUser { UserName = request.UserName.Trim() };
            var created = await userManager.CreateAsync(user, request.Password);
            if (!created.Succeeded)
            {
                return SetupResult.Invalid(ToValidationErrors(created)); // the transaction is rolled back
            }

            ThrowIfFailed(await userManager.AddToRoleAsync(user, Roles.Admin), "add the first user to the Admin role");

            await transaction.CommitAsync(cancellationToken);
            logger.LogInformation("Setup done. Admin account '{UserName}' created", user.UserName);
            return SetupResult.Success;
        }
        finally
        {
            setupLock.Semaphore.Release();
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
