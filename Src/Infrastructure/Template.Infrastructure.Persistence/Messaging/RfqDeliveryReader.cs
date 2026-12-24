#nullable enable
using Microsoft.EntityFrameworkCore;
using Template.Application.Interfaces.Sourcing;
using Template.Infrastructure.Persistence.Contexts;

namespace Template.Infrastructure.Persistence.Messaging;

/// <summary>Reads the notification deliveries of one RFQ; there are at most a few for each invited supplier.</summary>
public sealed class RfqDeliveryReader(ApplicationDbContext dbContext) : IRfqDeliveryReader
{
    public async Task<IReadOnlyList<SupplierDelivery>> ListLatestAsync(Guid rfqId, CancellationToken cancellationToken)
    {
        var deliveries = await dbContext.Set<NotificationDelivery>().AsNoTracking()
            .Where(delivery => delivery.AggregateId == rfqId && delivery.RecipientType == "Supplier")
            .OrderByDescending(delivery => delivery.CreatedAtUtc)
            .Select(delivery => new SupplierDelivery(delivery.RecipientId, delivery.Template, delivery.Channel, delivery.Status,
                delivery.LastFailureCode, delivery.CreatedAtUtc, delivery.CompletedAtUtc))
            .ToListAsync(cancellationToken);
        return deliveries.DistinctBy(delivery => delivery.SupplierId).ToArray();
    }
}
