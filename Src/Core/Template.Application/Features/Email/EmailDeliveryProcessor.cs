#nullable enable
using Microsoft.Extensions.Logging;
using Template.Application.Features.Purchasing;
using Template.Application.Interfaces;
using Template.Application.Interfaces.Email;
using Template.Application.Interfaces.Files;
using Template.Application.Interfaces.Purchasing;
using Template.Application.Interfaces.Sourcing;
using Template.Application.Interfaces.Suppliers;
using Template.Application.Logging;
using Template.Application.Services.Procurement;
using Template.Domain.Purchasing;
using Template.Domain.Sourcing;
using Template.Domain.Suppliers;

namespace Template.Application.Features.Email;

/// <summary>Attempt limits and exponential delays of one e-mail delivery.</summary>
public sealed record EmailRetryPolicy(int MaxAttempts, TimeSpan LeaseDuration, TimeSpan FirstRetryDelay, TimeSpan MaxRetryDelay)
{
    public TimeSpan DelayAfter(int attempt) =>
        TimeSpan.FromTicks((long)Math.Min(MaxRetryDelay.Ticks, FirstRetryDelay.Ticks * Math.Pow(2, Math.Max(attempt, 1) - 1)));
}

public enum EmailDeliveryOutcome
{
    /// <summary>No delivery was due.</summary>
    None,
    Sent,
    Retrying,
    Failed,
    Skipped
}

/// <summary>
/// Worker use case of the e-mail queue: leases one delivery, composes the message from the current data, sends it and
/// records the outcome. No database transaction is open while the mail server answers. The outcome of a purchase order
/// commits together with its delivery (PUR-007). Delivery is at least once: a crash after the server accepted the
/// message repeats it with the same delivery ID. A failure never changes a quotation (SRC-022).
/// </summary>
public sealed class EmailDeliveryProcessor(
    IEmailDeliveryQueue queue,
    IEmailSender sender,
    IRequestForQuotationRepository rfqs,
    IPurchaseOrderRepository orders,
    ISupplierRepository suppliers,
    IFileStorage files,
    ProcurementWriter writer,
    IInboundCorrelation correlation,
    ILogger<EmailDeliveryProcessor> logger)
{
    /// <summary>Attachments stay below the 10 MB request limit of common providers after Base64 encoding.</summary>
    public const int MaxAttachmentBytes = 7 * 1024 * 1024;

    public async Task<EmailDeliveryOutcome> ProcessNextAsync(string owner, EmailRetryPolicy policy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (await queue.ClaimNextAsync(owner, writer.UtcNow, policy.LeaseDuration, cancellationToken) is not { } delivery)
            return EmailDeliveryOutcome.None;
        if (delivery.CorrelationId is { } correlationId)
            correlation.Adopt(correlationId);

        string failureCode;
        var transient = true;
        try
        {
            // An attempt beyond the limit only happens when earlier ones ended the process before recording a result.
            if (delivery.Attempt > policy.MaxAttempts)
                return await EndAsync(delivery, owner, EmailDeliveryStatus.Failed, EmailFailureCodes.Unexpected, cancellationToken);
            if (await ComposeAsync(delivery, cancellationToken) is not { } message)
                return await EndAsync(delivery, owner, EmailDeliveryStatus.Skipped, EmailFailureCodes.Obsolete, cancellationToken);
            await sender.SendAsync(message, cancellationToken);
            return await EndAsync(delivery, owner, EmailDeliveryStatus.Sent, null, cancellationToken);
        }
        catch (EmailDeliveryException exception)
        {
            (failureCode, transient) = (exception.FailureCode, exception.IsTransient);
        }
        catch (FileStorageUnavailableException)
        {
            failureCode = EmailFailureCodes.AttachmentUnavailable;
        }

        if (!transient || delivery.Attempt >= policy.MaxAttempts)
            return await EndAsync(delivery, owner, EmailDeliveryStatus.Failed, failureCode, cancellationToken);
        await queue.RescheduleAsync(delivery.Id, owner, failureCode, writer.UtcNow + policy.DelayAfter(delivery.Attempt), cancellationToken);
        logger.LogInformation(LogEvents.EmailDeliveryRetrying, "E-mail delivery {DeliveryId} attempt {Attempt} failed with {FailureCode}; retrying",
            delivery.Id, delivery.Attempt, failureCode);
        return EmailDeliveryOutcome.Retrying;
    }

    /// <summary>The message, or <c>null</c> when the notified fact no longer holds.</summary>
    private async Task<EmailMessage?> ComposeAsync(EmailDelivery delivery, CancellationToken cancellationToken)
    {
        if (delivery.AggregateType == nameof(PurchaseOrder))
        {
            var order = await orders.FindAsync(delivery.AggregateId, cancellationToken);
            if (order is null || order.Status == PurchaseOrderStatus.Cancelled || order.Number is null || order.DocumentFileId is not { } fileId
                || order.NotificationStatus != PurchaseOrderNotificationStatus.Pending)
                return null;
            var (address, context) = await RecipientAsync(delivery, cancellationToken);
            var attachment = new EmailAttachment($"{order.Number}.pdf", "application/pdf", await ReadAsync(fileId, cancellationToken));
            return Message(delivery, address, context, EmailTemplates.Order(order, context), [attachment]);
        }

        var rfq = await rfqs.FindAsync(delivery.AggregateId, cancellationToken);
        if (rfq is null || rfq.Status != RfqStatus.Published || rfq.DeadlineUtc is not { } deadline || deadline <= writer.UtcNow)
            return null;
        var (recipient, details) = await RecipientAsync(delivery, cancellationToken);
        return Message(delivery, recipient, details, EmailTemplates.Quotation(delivery.Template, rfq, details), []);
    }

    /// <summary>The first contact with an address, read now so that a corrected address is used by the next attempt.</summary>
    private async Task<(string Address, EmailContext Context)> RecipientAsync(EmailDelivery delivery, CancellationToken cancellationToken)
    {
        var supplier = await suppliers.FindAsync(delivery.RecipientId, cancellationToken);
        SupplierContact? contact = supplier?.Contacts.FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate.Email));
        if (supplier is null || contact is null)
            throw new EmailDeliveryException(EmailFailureCodes.MissingAddress, isTransient: false);
        var settings = await writer.SettingsAsync(cancellationToken);
        return (contact.Email!, new EmailContext(settings.DisplayName, settings.TimeZone, contact.Name, supplier.LegalName, supplier.Country));
    }

    private static EmailMessage Message(
        EmailDelivery delivery, string address, EmailContext context, EmailContent content, IReadOnlyList<EmailAttachment> attachments) =>
        new(delivery.Id, context.ContactName, address, content.Subject, content.TextBody, content.HtmlBody, attachments);

    private async Task<ReadOnlyMemory<byte>> ReadAsync(Guid fileId, CancellationToken cancellationToken)
    {
        await using var content = await files.OpenReadAsync(fileId, cancellationToken)
            ?? throw new EmailDeliveryException(EmailFailureCodes.AttachmentUnavailable, isTransient: false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxAttachmentBytes)
                throw new EmailDeliveryException(EmailFailureCodes.Rejected, isTransient: false);
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private async Task<EmailDeliveryOutcome> EndAsync(
        EmailDelivery delivery, string owner, EmailDeliveryStatus status, string? failureCode, CancellationToken cancellationToken)
    {
        // Forget what the composition read: the order may have changed while the mail server answered.
        await writer.RollbackAsync();
        await writer.BeginAsync(cancellationToken);
        // The order row first, like every other order command; the lock keeps the version current until the commit.
        var order = delivery.AggregateType == nameof(PurchaseOrder)
            ? await orders.FindForUpdateAsync(delivery.AggregateId, cancellationToken)
            : null;
        if (!await queue.CompleteAsync(delivery.Id, owner, status, failureCode, writer.UtcNow, cancellationToken))
        {
            await writer.RollbackAsync();
            return EmailDeliveryOutcome.None;
        }

        if (order is not null && status != EmailDeliveryStatus.Skipped)
            RecordOnOrder(order, status, failureCode);
        var error = await writer.CommitAsync(_ => Task.FromResult<long?>(null), null, cancellationToken);
        if (error is not null)
            throw new InvalidOperationException("The outcome of an e-mail delivery could not be recorded.");

        if (status == EmailDeliveryStatus.Failed)
            logger.LogWarning(LogEvents.EmailDeliveryFailed, "E-mail delivery {DeliveryId} of {Template} failed after attempt {Attempt} with {FailureCode}",
                delivery.Id, delivery.Template, delivery.Attempt, failureCode);
        else
            logger.LogInformation(LogEvents.EmailDeliveryEnded, "E-mail delivery {DeliveryId} of {Template} ended as {Status}", delivery.Id, delivery.Template, status);
        return status switch
        {
            EmailDeliveryStatus.Sent => EmailDeliveryOutcome.Sent,
            EmailDeliveryStatus.Failed => EmailDeliveryOutcome.Failed,
            _ => EmailDeliveryOutcome.Skipped
        };
    }

    /// <summary>Only one delivery of an order is open at a time: a new attempt needs the previous one to have failed.</summary>
    private void RecordOnOrder(PurchaseOrder order, EmailDeliveryStatus status, string? failureCode)
    {
        var attempt = order.NotificationAttempts;
        var sent = status == EmailDeliveryStatus.Sent;
        var recorded = sent
            ? order.RecordNotificationSent(attempt, writer.UtcNow, writer.CorrelationId)
            : order.RecordNotificationFailed(attempt, failureCode!, writer.UtcNow, writer.CorrelationId);
        if (!recorded)
            return;
        writer.Audit(sent ? PurchasingAudit.NotificationSent : PurchasingAudit.NotificationFailed, PurchasingAudit.Resource, order.Id, ruleIds: ["PUR-007"],
            details: sent
                ? new Dictionary<string, string> { ["supplierId"] = order.SupplierId.ToString(), ["attempt"] = PurchasingAudit.Text(attempt) }
                : new Dictionary<string, string> { ["failureCode"] = failureCode!, ["attempt"] = PurchasingAudit.Text(attempt) });
        writer.Stage(order.DomainEvents);
        order.ClearDomainEvents();
    }
}
