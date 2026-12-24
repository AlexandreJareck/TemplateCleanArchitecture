#nullable enable
using Microsoft.EntityFrameworkCore;
using Template.Application.Interfaces.Access;
using Template.Domain.Access;
using Template.Infrastructure.Persistence.Contexts;

namespace Template.Infrastructure.Persistence.Repositories;

public sealed class TwoStepRepository(ApplicationDbContext context) : ITwoStepRepository
{
    public Task<TwoStepSignIn?> FindAsync(Guid userId, CancellationToken cancellationToken) =>
        context.Set<TwoStepSignIn>().SingleOrDefaultAsync(item => item.Id == userId, cancellationToken);

    public Task<bool> IsEnabledAsync(Guid userId, CancellationToken cancellationToken) =>
        context.Set<TwoStepSignIn>().AnyAsync(item => item.Id == userId && item.EnabledAtUtc != null, cancellationToken);

    public void Add(TwoStepSignIn item) => context.Add(item);

    public void Remove(TwoStepSignIn item) => context.Remove(item);
}
