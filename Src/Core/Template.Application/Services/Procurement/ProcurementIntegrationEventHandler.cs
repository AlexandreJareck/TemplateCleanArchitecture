#nullable enable
using Template.Application.Features.Approvals;
using Template.Application.Features.Email;
using Template.Application.Features.Purchasing;
using Template.Application.Interfaces;
using Template.Application.Interfaces.Approvals;
using Template.Application.Interfaces.Email;
using Template.Application.Interfaces.Messaging;
using Template.Application.Messaging.Procurement;

namespace Template.Application.Services.Procurement;

/// <summary>
/// Application use case behind every Worker consumer: the projection consumer applies its protected projection effect;
/// the notification consumer (Phase 29, SRC-022) records one delivery per recipient, queued for
/// e-mail when the channel is enabled. Both are effectively once
/// through the durable Inbox (INT-003). The approval consumer (Phase 31, APR-001) starts the orchestration, which is
/// idempotent by its deterministic instance ID. The purchasing consumer (Phase 32, PUR-001/007) commits each effect with
/// its Inbox entry.
/// </summary>
public sealed class ProcurementIntegrationEventHandler(
    IProcurementEventEffectStore effects,
    INotificationDeliveryStore notifications,
    ApprovalWorkflowStarter approvals,
    PurchasingEventHandler purchasing,
    IEmailSender email,
    IApprovalInstanceRepository approvalInstances,
    IClock clock) : IProcurementIntegrationEventHandler
{
    public async Task<InboxApplyResult> HandleAsync(
        string consumerName,
        IntegrationEventEnvelope envelope,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerName);
        ProcurementIntegrationEventContract.Validate(envelope);
        if (string.Equals(consumerName, ProcurementConsumers.Approval, StringComparison.Ordinal))
            return await approvals.HandleAsync(envelope, cancellationToken);
        if (string.Equals(consumerName, ProcurementConsumers.Purchasing, StringComparison.Ordinal))
            return await purchasing.HandleAsync(envelope, cancellationToken);
        if (string.Equals(consumerName, ProcurementConsumers.Notification, StringComparison.Ordinal))
            return await notifications.DeliverOnceAsync(consumerName, envelope, await PlanAsync(envelope, cancellationToken), clock.UtcNow, cancellationToken);
        return await effects.ApplyOnceAsync(consumerName, envelope, clock.UtcNow, cancellationToken);
    }

    private async Task<IReadOnlyList<NotificationRequest>> PlanAsync(IntegrationEventEnvelope envelope, CancellationToken cancellationToken)
    {
        var requests = RfqNotificationPlanner.Plan(envelope);
        if (!email.IsEnabled)
            return requests;
        var byEmail = requests.Select(request => request with { Channel = NotificationChannel.Email }).ToList();
        // The buyer who submitted the award also reads how its approval ended; the event names only the requester.
        if (byEmail is [{ RecipientType: RfqNotificationPlanner.UserRecipient } requester] && EmailTemplates.IsApprovalOutcome(requester.Template)
            && (await approvalInstances.FindAsync(requester.AggregateId, cancellationToken))?.SubmittedBy is { } buyer && buyer != requester.RecipientId)
            byEmail.Add(requester with { RecipientId = buyer });
        return byEmail;
    }
}
