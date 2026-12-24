#nullable enable
namespace Template.Application.Interfaces.Email;

public sealed record EmailAttachment(string FileName, string MediaType, ReadOnlyMemory<byte> Content);

/// <summary>
/// One message for one recipient. <paramref name="DeliveryId"/> is stable across attempts, so the adapter derives the
/// message identity from it and a provider that supports idempotency drops a repeated send.
/// </summary>
public sealed record EmailMessage(
    Guid DeliveryId, string RecipientName, string RecipientAddress, string Subject, string TextBody, string HtmlBody,
    IReadOnlyList<EmailAttachment> Attachments);

/// <summary>Safe delivery failure: a stable code without addresses, credentials or server replies.</summary>
public sealed class EmailDeliveryException(string failureCode, bool isTransient, Exception? innerException = null)
    : Exception($"E-mail delivery failed with {failureCode}.", innerException)
{
    public string FailureCode { get; } = failureCode;

    /// <summary><c>true</c> when a later attempt may succeed (timeout, outage, throttling, refused credentials).</summary>
    public bool IsTransient { get; } = isTransient;
}

/// <summary>Outbound e-mail channel (event catalog §3). Completion means the mail server accepted the message.</summary>
public interface IEmailSender
{
    /// <summary><c>false</c> keeps every notification on the local channel; nothing is queued for e-mail.</summary>
    bool IsEnabled { get; }

    /// <exception cref="EmailDeliveryException">The message was not accepted.</exception>
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}

/// <summary>Default of hosts that send no e-mail (WebApi, WorkflowFunctions) and of a disabled channel.</summary>
public sealed class DisabledEmailSender : IEmailSender
{
    public bool IsEnabled => false;

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken) =>
        throw new EmailDeliveryException(EmailFailureCodes.Disabled, isTransient: true);
}

public static class EmailFailureCodes
{
    public const string Disabled = "email.disabled";

    /// <summary>The mail server could not be reached, timed out or asked to try again.</summary>
    public const string Unavailable = "email.unavailable";

    /// <summary>The mail server refused the configured credentials or the secure connection.</summary>
    public const string NotAuthorized = "email.not-authorized";

    /// <summary>The mail server permanently refused the message or the recipient.</summary>
    public const string Rejected = "email.rejected";

    /// <summary>The recipient has no usable e-mail address.</summary>
    public const string MissingAddress = "email.missing-address";

    /// <summary>The attachment could not be read from the file storage.</summary>
    public const string AttachmentUnavailable = "email.attachment-unavailable";

    /// <summary>Any other failure while preparing or sending the message.</summary>
    public const string Unexpected = "email.unexpected";

    /// <summary>The notified fact no longer holds (closed quotation, cancelled order); nothing was sent.</summary>
    public const string Obsolete = "email.obsolete";
}

/// <summary>A leased e-mail delivery: IDs and template only; the address is read when the message is composed.</summary>
public sealed record EmailDelivery(
    Guid Id, string Template, Guid RecipientId, string AggregateType, Guid AggregateId, int Attempt, string? CorrelationId);

public enum EmailDeliveryStatus
{
    Sent,
    Failed,
    Skipped
}

/// <summary>Durable e-mail queue over the notification deliveries. Leases are safe across Worker instances.</summary>
public interface IEmailDeliveryQueue
{
    /// <summary>Leases the oldest due delivery and counts the attempt, so an attempt that crashes the process also counts.</summary>
    Task<EmailDelivery?> ClaimNextAsync(string owner, DateTime nowUtc, TimeSpan leaseDuration, CancellationToken cancellationToken);

    /// <summary>
    /// Ends the delivery inside the active unit-of-work transaction; <c>false</c> when the lease now belongs to another owner.
    /// </summary>
    Task<bool> CompleteAsync(
        Guid id, string owner, EmailDeliveryStatus status, string? failureCode, DateTime nowUtc, CancellationToken cancellationToken);

    /// <summary>Releases the lease and schedules the next attempt.</summary>
    Task RescheduleAsync(Guid id, string owner, string failureCode, DateTime nextAttemptAtUtc, CancellationToken cancellationToken);
}
