using Microsoft.AspNetCore.Identity;
using Template.Application.Security;
using Template.Infrastructure.Identity.Models;

namespace Template.Infrastructure.Identity.Seeds;

/// <summary>
/// First administrator of an installation without demo data (USR-002): created from runtime configuration only while
/// no user has the Administrator role. The password is temporary. Existing users are never changed or promoted.
/// </summary>
public static class InitialAdministrator
{
    public static async Task SeedAsync(UserManager<ApplicationUser> userManager, string? userName, string? password)
    {
        if (string.IsNullOrWhiteSpace(userName) || (await userManager.GetUsersInRoleAsync(SeededRoles.Administrator)).Count > 0)
            return;
        if (string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException("InitialAdministrator:Password is required when InitialAdministrator:UserName is set.");

        var user = new ApplicationUser { UserName = userName.Trim(), Name = userName.Trim(), MustChangePassword = true };
        EnsureSucceeded(await userManager.CreateAsync(user, password));
        EnsureSucceeded(await userManager.AddToRoleAsync(user, SeededRoles.Administrator));
    }

    private static void EnsureSucceeded(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(
                $"Creating the initial administrator failed: {string.Join(", ", result.Errors.Select(error => error.Code))}.");
    }
}
