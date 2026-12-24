#nullable enable
using Microsoft.EntityFrameworkCore;
using Template.Application.Interfaces.Email;
using Template.Infrastructure.Persistence.Contexts;

namespace Template.Infrastructure.Persistence.Messaging;

/// <summary>Leased e-mail queue over <c>MessagingNotificationDeliveries</c> (<c>FOR UPDATE SKIP LOCKED</c>).</summary>
public sealed class EmailDeliveryQueue(ApplicationDbContext dbContext) : IEmailDeliveryQueue
{
    public async Task<EmailDelivery?> ClaimNextAsync(string owner, DateTime nowUtc, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        if (!dbContext.Database.IsRelational())
            return await LeaseAsync(await dbContext.Set<NotificationDelivery>()
                .Where(delivery => delivery.NextAttemptAtUtc <= nowUtc && (delivery.ClaimExpiresAtUtc == null || delivery.ClaimExpiresAtUtc <= nowUtc))
                .OrderBy(delivery => delivery.NextAttemptAtUtc).ThenBy(delivery => delivery.Id)
                .FirstOrDefaultAsync(cancellationToken), owner, nowUtc + leaseDuration, cancellationToken);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var rows = await dbContext.Set<NotificationDelivery>().FromSqlInterpolated($$"""
            SELECT * FROM "MessagingNotificationDeliveries"
            WHERE "NextAttemptAtUtc" <= {{nowUtc}} AND ("ClaimExpiresAtUtc" IS NULL OR "ClaimExpiresAtUtc" <= {{nowUtc}})
            ORDER BY "NextAttemptAtUtc", "Id"
            FOR UPDATE SKIP LOCKED
            LIMIT 1
            """).ToListAsync(cancellationToken);
        var lease = await LeaseAsync(rows.SingleOrDefault(), owner, nowUtc + leaseDuration, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return lease;
    }

    public async Task<bool> CompleteAsync(
        Guid id, string owner, EmailDeliveryStatus status, string? failureCode, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (await OwnedAsync(id, owner, cancellationToken) is not { } row)
            return false;
        row.Complete(status.ToString(), failureCode, nowUtc);
        return true;
    }

    public async Task<bool> DistributeAsync(
        Guid id, string owner, IReadOnlyCollection<Guid> memberIds, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (await OwnedAsync(id, owner, cancellationToken) is not { } row)
            return false;
        dbContext.AddRange(memberIds.Distinct().Select(memberId => row.ForMember(memberId, nowUtc)));
        row.Complete(nameof(EmailDeliveryStatus.Distributed), null, nowUtc);
        return true;
    }

    public async Task RescheduleAsync(Guid id, string owner, string failureCode, DateTime nextAttemptAtUtc, CancellationToken cancellationToken)
    {
        dbContext.ChangeTracker.Clear();
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        if (await OwnedAsync(id, owner, cancellationToken) is not { } row)
            return;
        row.Reschedule(failureCode, nextAttemptAtUtc);
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
            await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Locks the row, so another instance cannot take over an expired lease between the check and the commit.</summary>
    private async Task<NotificationDelivery?> OwnedAsync(Guid id, string owner, CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational())
            return await dbContext.Set<NotificationDelivery>()
                .SingleOrDefaultAsync(delivery => delivery.Id == id && delivery.ClaimOwner == owner, cancellationToken);
        var rows = await dbContext.Set<NotificationDelivery>().FromSqlInterpolated($$"""
            SELECT * FROM "MessagingNotificationDeliveries" WHERE "Id" = {{id}} AND "ClaimOwner" = {{owner}} FOR UPDATE
            """).ToListAsync(cancellationToken);
        return rows.SingleOrDefault();
    }

    private async Task<EmailDelivery?> LeaseAsync(
        NotificationDelivery? row, string owner, DateTime expiresAtUtc, CancellationToken cancellationToken)
    {
        if (row is null)
            return null;
        row.Claim(owner, expiresAtUtc);
        await dbContext.SaveChangesAsync(cancellationToken);
        return new EmailDelivery(row.Id, row.Template, row.RecipientId, row.AggregateType, row.AggregateId, row.AttemptCount, row.CorrelationId,
            row.RecipientType, row.RecipientRole);
    }
}
