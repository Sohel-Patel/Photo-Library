using Microsoft.AspNetCore.Identity;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.Auth;

internal static class UserRoles
{
    /// <summary>The one role that goes into the access token: admin if the user is one, else user.</summary>
    public static async Task<string> GetRoleAsync(this UserManager<AppUser> users, AppUser user) =>
        (await users.GetRolesAsync(user)).Contains(Roles.Admin) ? Roles.Admin : Roles.User;
}
