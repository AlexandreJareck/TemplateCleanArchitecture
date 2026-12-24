using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Template.Application.Common.Results;
using Template.Application.Features.Access.Users;
using Template.Application.Interfaces.Access;
using Template.Application.Security;
using Template.Application.Wrappers;
using Template.Infrastructure.Identity.Contexts;
using Template.Infrastructure.Identity.Models;

namespace Template.Infrastructure.Identity.Sessions;

/// <summary>
/// ASP.NET Core Identity adapter of <see cref="IUserAdministration"/>. Blocking uses the Identity lockout, which the
/// approver directory, the assignment checks and the legacy sign-in already respect.
/// </summary>
public sealed class IdentityUserAdministration(UserManager<ApplicationUser> userManager, IdentityContext identityContext) : IUserAdministration
{
    /// <summary>Transaction-scoped advisory lock: administration changes are rare and run one at a time (USR-005).</summary>
    private const long AdministrationLock = 7_305_001;

    /// <summary>Most users that one recovery request reaches when they share an address.</summary>
    private const int MaxRecoveryMatches = 5;

    public async Task<UserAccount?> FindAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await identityContext.Users.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == userId, cancellationToken);
        if (user is null)
            return null;

        var roles = await (
                from link in identityContext.UserRoles
                join role in identityContext.Roles on link.RoleId equals role.Id
                where link.UserId == userId
                select role.Name)
            .ToListAsync(cancellationToken);
        return new UserAccount(
            user.Id,
            user.UserName ?? string.Empty,
            user.Name,
            user.Email,
            user.LockoutEnd is null || user.LockoutEnd <= DateTimeOffset.UtcNow,
            user.MustChangePassword,
            roles.OfType<string>().Order(StringComparer.Ordinal).ToArray(),
            DateTime.SpecifyKind(user.Created, DateTimeKind.Utc),
            Version(user.ConcurrencyStamp));
    }

    public async Task<IReadOnlyList<UserAccount>> FindForRecoveryAsync(string identifier, CancellationToken cancellationToken)
    {
        var name = userManager.NormalizeName(identifier);
        var ids = await identityContext.Users.Where(user => user.NormalizedUserName == name).Select(user => user.Id).ToListAsync(cancellationToken);
        if (ids.Count == 0)
        {
            var address = userManager.NormalizeEmail(identifier);
            ids = await identityContext.Users.Where(user => user.NormalizedEmail == address)
                .OrderBy(user => user.Id).Select(user => user.Id).Take(MaxRecoveryMatches).ToListAsync(cancellationToken);
        }

        var accounts = new List<UserAccount>();
        foreach (var id in ids)
        {
            if (await FindAsync(id, cancellationToken) is { } account)
                accounts.Add(account);
        }

        return accounts;
    }

    public async Task<IReadOnlyList<RoleSummary>> ListRolesAsync(CancellationToken cancellationToken)
    {
        var roles = await identityContext.Roles.AsNoTracking().Select(role => new { role.Id, role.Name }).ToListAsync(cancellationToken);
        var permissions = (await identityContext.RoleClaims.AsNoTracking()
                .Where(claim => claim.ClaimType == Permissions.ClaimType)
                .Select(claim => new { claim.RoleId, claim.ClaimValue })
                .ToListAsync(cancellationToken))
            .Where(claim => Permissions.IsKnown(claim.ClaimValue))
            .ToLookup(claim => claim.RoleId, claim => claim.ClaimValue!);

        return roles
            .Select(role => new RoleSummary(role.Name ?? string.Empty, permissions[role.Id].Distinct().Order(StringComparer.Ordinal).ToArray()))
            .OrderBy(role => role.Name, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<Result<T>> ExecuteAsync<T>(Func<CancellationToken, Task<Result<T>>> change, CancellationToken cancellationToken)
    {
        // The in-memory provider of the Test environment has no transactions.
        if (!identityContext.Database.IsRelational())
            return await change(cancellationToken);

        await using var transaction = await identityContext.Database.BeginTransactionAsync(cancellationToken);
        await identityContext.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({AdministrationLock})", cancellationToken);
        var result = await change(cancellationToken);
        if (result.IsSuccess)
            await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<bool> AnyOtherActiveAdministratorAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        return await (
                from link in identityContext.UserRoles
                join claim in identityContext.RoleClaims on link.RoleId equals claim.RoleId
                join user in identityContext.Users on link.UserId equals user.Id
                where user.Id != userId
                    && claim.ClaimType == Permissions.ClaimType && claim.ClaimValue == Permissions.AccessUsersManage
                    && (user.LockoutEnd == null || user.LockoutEnd <= now)
                select user.Id)
            .AnyAsync(cancellationToken);
    }

    public async Task<Result<Guid>> CreateAsync(NewUserAccount account, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = account.UserName,
            Name = account.DisplayName,
            Email = account.Email,
            MustChangePassword = true
        };
        if (Failure(account.TemporaryPassword is { } password ? await userManager.CreateAsync(user, password) : await userManager.CreateAsync(user)) is { } error)
            return error;
        if (account.Roles.Count > 0 && Failure(await userManager.AddToRolesAsync(user, account.Roles)) is { } roleError)
            return roleError;
        return user.Id;
    }

    public Task<ApplicationError?> UpdateProfileAsync(Guid userId, string displayName, string? email, CancellationToken cancellationToken) =>
        ChangeAsync(userId, async user =>
        {
            user.Name = displayName;
            if (user.Email != email)
            {
                user.Email = email;
                user.EmailConfirmed = false;
            }

            return Failure(await userManager.UpdateAsync(user));
        }, cancellationToken);

    public Task<ApplicationError?> SetRolesAsync(Guid userId, IReadOnlyList<string> roles, CancellationToken cancellationToken) =>
        ChangeAsync(userId, async user =>
        {
            var current = await userManager.GetRolesAsync(user);
            var removed = current.Except(roles, StringComparer.Ordinal).ToArray();
            var added = roles.Except(current, StringComparer.Ordinal).ToArray();
            if (removed.Length > 0 && Failure(await userManager.RemoveFromRolesAsync(user, removed)) is { } error)
                return error;
            return added.Length > 0 ? Failure(await userManager.AddToRolesAsync(user, added)) : null;
        }, cancellationToken);

    public Task<ApplicationError?> SetActiveAsync(Guid userId, bool active, CancellationToken cancellationToken) =>
        ChangeAsync(userId, async user =>
        {
            user.LockoutEnabled = true;
            user.LockoutEnd = active ? null : DateTimeOffset.MaxValue;
            // The new stamp invalidates every token already issued; it is stored by the same update.
            return Failure(await userManager.UpdateSecurityStampAsync(user));
        }, cancellationToken);

    public Task<ApplicationError?> ResetPasswordAsync(Guid userId, string temporaryPassword, CancellationToken cancellationToken) =>
        ChangeAsync(userId, async user =>
        {
            var token = await userManager.GeneratePasswordResetTokenAsync(user);
            user.MustChangePassword = true;
            return Failure(await userManager.ResetPasswordAsync(user, token, temporaryPassword));
        }, cancellationToken);

    public Task<ApplicationError?> SetPasswordAsync(Guid userId, string password, CancellationToken cancellationToken) =>
        ChangeAsync(userId, async user =>
        {
            if (user.MustChangePassword && await userManager.CheckPasswordAsync(user, password))
                return ApplicationError.Validation("password", "The new password must differ from the temporary one.");
            var token = await userManager.GeneratePasswordResetTokenAsync(user);
            user.MustChangePassword = false;
            user.EmailConfirmed = true;
            return Failure(await userManager.ResetPasswordAsync(user, token, password), "password");
        }, cancellationToken);

    private async Task<ApplicationError?> ChangeAsync(Guid userId, Func<ApplicationUser, Task<ApplicationError?>> change, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = await userManager.FindByIdAsync(userId.ToString());
        return user is null ? UserAdministration.NotFound : await change(user);
    }

    /// <summary>Opaque version of the concurrency stamp, which Identity replaces on every stored change.</summary>
    internal static long Version(string? concurrencyStamp) =>
        Math.Max(1, BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(concurrencyStamp ?? string.Empty))) & long.MaxValue);

    /// <summary>Maps the Identity error codes an administrator can cause; any other one is a defect.</summary>
    private static ApplicationError? Failure(IdentityResult result, string passwordField = "temporaryPassword")
    {
        if (result.Succeeded)
            return null;

        var codes = result.Errors.Select(error => error.Code).ToArray();
        if (codes.Contains(nameof(IdentityErrorDescriber.DuplicateUserName)))
            return UserAdministration.UserNameDuplicate;
        if (codes.Contains(nameof(IdentityErrorDescriber.ConcurrencyFailure)))
            return new ApplicationError(ProblemCodes.VersionMismatch, ErrorCategory.PreconditionFailed, "The resource changed since it was read.");
        if (codes.Contains(nameof(IdentityErrorDescriber.InvalidUserName)))
            return ApplicationError.Validation("userName", "The user name has characters that are not allowed.");
        if (codes.All(code => code.StartsWith("Password", StringComparison.Ordinal)))
            return ApplicationError.Validation(passwordField, string.Join(' ', result.Errors.Select(error => error.Description)));
        throw new InvalidOperationException($"Identity refused the change: {string.Join(", ", codes)}.");
    }
}
