using Microsoft.EntityFrameworkCore;
using Shouldly;
using Template.Application.Interfaces;
using Template.Application.Interfaces.Email;
using Template.Application.Interfaces.Purchasing;
using Template.Infrastructure.Persistence.Messaging;
using Template.Infrastructure.Persistence.Repositories;

namespace Template.Integration.Tests.Data;

/// <summary>E-mail queue on the in-memory provider; the locks are proven by the PostgreSQL suite.</summary>
public sealed class EmailDeliveryQueueTests : BaseEfRepoTestFixture
{
    private static readonly DateTime Now = new(2027, 3, 1, 13, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    private readonly EmailDeliveryQueue queue;

    public EmailDeliveryQueueTests() => queue = new EmailDeliveryQueue(dbContext);

    [Fact]
    public async Task AQueuedOrder_IsLeased_Rescheduled_AndCompletedByItsOwnerOnly()
    {
        (await NotifyAsync(enabled: true)).ShouldBe(SupplierNotificationOutcome.Queued);

        var first = (await queue.ClaimNextAsync("a", Now, Lease, default)).ShouldNotBeNull();
        (first.Attempt, first.CorrelationId, first.AggregateType).ShouldBe((1, "trace-queue", "PurchaseOrder"));
        (await queue.ClaimNextAsync("b", Now, Lease, default)).ShouldBeNull();
        await queue.RescheduleAsync(first.Id, "b", EmailFailureCodes.Unavailable, Now, default);
        (await queue.ClaimNextAsync("b", Now, Lease, default)).ShouldBeNull();

        await queue.RescheduleAsync(first.Id, "a", EmailFailureCodes.Unavailable, Now.AddMinutes(1), default);
        (await queue.ClaimNextAsync("b", Now, Lease, default)).ShouldBeNull();
        (await queue.ClaimNextAsync("b", Now.AddMinutes(1), Lease, default)).ShouldNotBeNull().Attempt.ShouldBe(2);

        (await queue.CompleteAsync(first.Id, "a", EmailDeliveryStatus.Sent, null, Now, default)).ShouldBeFalse();
        (await queue.CompleteAsync(first.Id, "b", EmailDeliveryStatus.Failed, EmailFailureCodes.Rejected, Now, default)).ShouldBeTrue();
        await dbContext.SaveChangesAsync();
        (await queue.ClaimNextAsync("b", Now.AddDays(1), Lease, default)).ShouldBeNull();
        var row = await dbContext.Set<NotificationDelivery>().SingleAsync();
        (row.Status, row.LastFailureCode, row.CompletedAtUtc, row.ClaimOwner).ShouldBe(("Failed", EmailFailureCodes.Rejected, Now, null));
    }

    [Fact]
    public async Task ARoleGroup_BecomesOneDeliveryPerMember_ForItsOwnerOnly()
    {
        var group = new NotificationDelivery(Guid.NewGuid(), "synthetic.v1", Guid.NewGuid(), "synthetic.event", "Role", Guid.Empty, "synthetic.template",
            "ApprovalInstance", Guid.NewGuid(), Now, byEmail: true, "trace-group", "ProcurementManager");
        dbContext.Add(group);
        await dbContext.SaveChangesAsync();
        var claimed = (await queue.ClaimNextAsync("a", Now, Lease, default)).ShouldNotBeNull();
        (claimed.RecipientType, claimed.RecipientRole).ShouldBe(("Role", "ProcurementManager"));
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();

        (await queue.DistributeAsync(claimed.Id, "b", [first], Now, default)).ShouldBeFalse();
        (await queue.DistributeAsync(claimed.Id, "a", [first, second, first], Now, default)).ShouldBeTrue();
        await dbContext.SaveChangesAsync();

        var rows = await dbContext.Set<NotificationDelivery>().ToListAsync();
        rows.Single(row => row.Id == group.Id).Status.ShouldBe("Distributed");
        var members = rows.Where(row => row.Id != group.Id).ToArray();
        members.Select(row => row.RecipientId).ShouldBe([first, second], ignoreOrder: true);
        members.ShouldAllBe(row => row.RecipientType == "User" && row.RecipientRole == "ProcurementManager" && row.Status == "Pending"
            && row.EventId == group.EventId && row.Template == group.Template && row.CorrelationId == "trace-group");
        (await queue.ClaimNextAsync("a", Now, Lease, default)).ShouldNotBeNull().RecipientType.ShouldBe("User");
    }

    [Fact]
    public async Task T_SRC_022_e_TheNewestDeliveryOfEachSupplier_IsRead()
    {
        Guid rfq = Guid.NewGuid(), supplier = Guid.NewGuid(), other = Guid.NewGuid();
        dbContext.AddRange(Row(supplier, "first", 0), Row(supplier, "second", 5), Row(other, "first", 0), Row(supplier, "elsewhere", 9, Guid.NewGuid()));
        await dbContext.SaveChangesAsync();

        var latest = await new RfqDeliveryReader(dbContext).ListLatestAsync(rfq, default);

        latest.Select(item => (item.SupplierId, item.Template, item.Channel, item.Status)).ShouldBe(
            [(supplier, "second", "Email", "Pending"), (other, "first", "Email", "Pending")]);

        NotificationDelivery Row(Guid recipient, string template, int minutes, Guid? aggregate = null) => new(Guid.NewGuid(), "synthetic.v1", Guid.NewGuid(),
            "synthetic.event", "Supplier", recipient, template, "RequestForQuotation", aggregate ?? rfq, Now.AddMinutes(minutes), byEmail: true);
    }

    [Fact]
    public async Task WithoutTheChannel_TheNotificationIsOnlyRecorded()
    {
        (await NotifyAsync(enabled: false)).ShouldBe(SupplierNotificationOutcome.Delivered);
        (await queue.ClaimNextAsync("a", Now.AddDays(1), Lease, default)).ShouldBeNull();
        (await dbContext.Set<NotificationDelivery>().SingleAsync()).Channel.ShouldBe(NotificationDelivery.LocalChannel);
    }

    private async Task<SupplierNotificationOutcome> NotifyAsync(bool enabled)
    {
        var channel = new Channel(enabled);
        var outcome = await new SupplierOrderNotifier(dbContext, channel, channel).NotifyAsync(
            new SupplierOrderNotification(Guid.NewGuid(), Guid.NewGuid(), "PO-2027-000001", Guid.NewGuid(), Guid.NewGuid(), 1, "synthetic.v1", Now), default);
        await dbContext.SaveChangesAsync();
        return outcome;
    }

    private sealed class Channel(bool enabled) : IEmailSender, IRequestContext
    {
        public bool IsEnabled => enabled;
        public string CorrelationId => "trace-queue";

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
