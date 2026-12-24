using Microsoft.EntityFrameworkCore;
using Template.Application.Interfaces.Email;
using Template.Infrastructure.Identity.Contexts;

namespace Template.Infrastructure.Identity.Sessions;

/// <summary>
/// Identity adapter of <see cref="IInternalRecipients"/>, used only by the Worker to send e-mails. A blocked user
/// (locked out) is not active. The address is returned for one message and never logged.
/// </summary>
public sealed class IdentityInternalRecipients(IdentityContext identityContext) : IInternalRecipients
{
    public async Task<InternalRecipient?> FindAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await identityContext.Users.AsNoTracking().Where(candidate => candidate.Id == userId)
            .Select(candidate => new { candidate.Id, candidate.UserName, candidate.Name, candidate.Email, candidate.LockoutEnd })
            .SingleOrDefaultAsync(cancellationToken);
        return user is null
            ? null
            : new InternalRecipient(user.Id, string.IsNullOrWhiteSpace(user.Name) ? user.UserName ?? string.Empty : user.Name, user.Email,
                user.LockoutEnd is null || user.LockoutEnd <= DateTimeOffset.UtcNow);
    }

    public async Task<IReadOnlyList<Guid>> ListActiveMembersAsync(string role, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        return await (
                from user in identityContext.Users
                join userRole in identityContext.UserRoles on user.Id equals userRole.UserId
                join candidate in identityContext.Roles on userRole.RoleId equals candidate.Id
                where candidate.Name == role && (user.LockoutEnd == null || user.LockoutEnd <= now)
                orderby user.Id
                select user.Id)
            .ToListAsync(cancellationToken);
    }
}
