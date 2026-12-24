#nullable enable
using Microsoft.EntityFrameworkCore;
using Template.Application.Interfaces;
using Template.Application.Interfaces.Access;
using Template.Application.Messaging.Procurement;
using Template.Domain.Access;
using Template.Infrastructure.Persistence.Contexts;
using Template.Infrastructure.Persistence.Messaging;

namespace Template.Infrastructure.Persistence.Repositories;

public sealed class AccessLinkRepository(ApplicationDbContext context, IRequestContext requestContext) : IAccessLinkRepository
{
    private const string ConsumerName = "access.links";
    private const string EventType = "access.link.requested";

    public Task<AccessLink?> FindAsync(Guid userId, CancellationToken cancellationToken) =>
        context.Set<AccessLink>().SingleOrDefaultAsync(link => link.Id == userId, cancellationToken);

    public Task<AccessLink?> FindByTokenHashAsync(string tokenHash, CancellationToken cancellationToken) =>
        context.Set<AccessLink>().SingleOrDefaultAsync(link => link.TokenHash == tokenHash, cancellationToken);

    public void Add(AccessLink link) => context.Add(link);

    public void QueueMessage(AccessLink link, string template) => context.Add(new NotificationDelivery(
        Guid.NewGuid(), ConsumerName, link.RequestId, EventType, RfqNotificationPlanner.UserRecipient, link.UserId, template,
        nameof(AccessLink), link.RequestId, link.RequestedAtUtc, byEmail: true, requestContext.CorrelationId));
}
