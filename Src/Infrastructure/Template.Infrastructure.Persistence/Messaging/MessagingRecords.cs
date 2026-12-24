#nullable enable
namespace Template.Infrastructure.Persistence.Messaging;

public sealed class OutboxMessage
{
    private OutboxMessage() { }

    public OutboxMessage(
        Guid eventId, string eventType, int eventVersion, DateTime occurredAtUtc, string correlationId,
        Guid? causationId, string aggregateType, Guid aggregateId, string aggregateVersion, string payloadJson,
        DateTime createdAtUtc)
    {
        EventId = eventId;
        EventType = eventType;
        EventVersion = eventVersion;
        OccurredAtUtc = occurredAtUtc;
        CorrelationId = correlationId;
        CausationId = causationId;
        AggregateType = aggregateType;
        AggregateId = aggregateId;
        AggregateVersion = aggregateVersion;
        PayloadJson = payloadJson;
        CreatedAtUtc = createdAtUtc;
        NextAttemptAtUtc = createdAtUtc;
    }

    public Guid EventId { get; private set; }
    public string EventType { get; private set; } = string.Empty;
    public int EventVersion { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }
    public string CorrelationId { get; private set; } = string.Empty;
    public Guid? CausationId { get; private set; }
    public string AggregateType { get; private set; } = string.Empty;
    public Guid AggregateId { get; private set; }
    public string AggregateVersion { get; private set; } = string.Empty;
    public string PayloadJson { get; private set; } = "{}";
    public DateTime CreatedAtUtc { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTime NextAttemptAtUtc { get; private set; }
    public string? ClaimOwner { get; private set; }
    public DateTime? ClaimExpiresAtUtc { get; private set; }
    public DateTime? DispatchedAtUtc { get; private set; }
    public DateTime? PoisonedAtUtc { get; private set; }
    public string? LastFailureCode { get; private set; }

    public void Claim(string owner, DateTime expiresAtUtc)
    {
        ClaimOwner = owner;
        ClaimExpiresAtUtc = expiresAtUtc;
    }

    public void MarkDispatched(DateTime atUtc)
    {
        DispatchedAtUtc = atUtc;
        ClaimOwner = null;
        ClaimExpiresAtUtc = null;
        LastFailureCode = null;
    }

    public void MarkFailed(DateTime atUtc, DateTime nextAttemptAtUtc, int maxAttempts, string failureCode)
    {
        AttemptCount++;
        LastFailureCode = failureCode;
        ClaimOwner = null;
        ClaimExpiresAtUtc = null;
        NextAttemptAtUtc = nextAttemptAtUtc;
        if (AttemptCount >= maxAttempts)
            PoisonedAtUtc = atUtc;
    }
}

public sealed class InboxMessage
{
    private InboxMessage() { }

    public InboxMessage(string consumerName, Guid eventId, string eventType, DateTime receivedAtUtc)
    {
        ConsumerName = consumerName;
        EventId = eventId;
        EventType = eventType;
        ReceivedAtUtc = receivedAtUtc;
    }

    public string ConsumerName { get; private set; } = string.Empty;
    public Guid EventId { get; private set; }
    public string EventType { get; private set; } = string.Empty;
    public DateTime ReceivedAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }
    public void Complete(DateTime atUtc) => CompletedAtUtc = atUtc;
}

public sealed class ProcurementProjectionState
{
    private ProcurementProjectionState() { }

    public ProcurementProjectionState(
        string consumerName, string aggregateType, Guid aggregateId, string eventType,
        Guid eventId, string aggregateVersion, DateTime processedAtUtc)
    {
        ConsumerName = consumerName;
        AggregateType = aggregateType;
        AggregateId = aggregateId;
        EventType = eventType;
        LastEventId = eventId;
        LastAggregateVersion = aggregateVersion;
        ProcessedCount = 1;
        UpdatedAtUtc = processedAtUtc;
    }

    public string ConsumerName { get; private set; } = string.Empty;
    public string AggregateType { get; private set; } = string.Empty;
    public Guid AggregateId { get; private set; }
    public string EventType { get; private set; } = string.Empty;
    public Guid LastEventId { get; private set; }
    public string LastAggregateVersion { get; private set; } = string.Empty;
    public long ProcessedCount { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public void Apply(Guid eventId, string aggregateVersion, DateTime processedAtUtc)
    {
        LastEventId = eventId;
        LastAggregateVersion = aggregateVersion;
        ProcessedCount++;
        UpdatedAtUtc = processedAtUtc;
    }
}

/// <summary>
/// Notification delivery (SRC-022, PUR-007): one row per (event, recipient, template), written in the same transaction
/// as the Inbox entry. A local delivery is only recorded; an e-mail delivery is a leased queue entry. The address is
/// never stored here.
/// </summary>
public sealed class NotificationDelivery
{
    public const string LocalChannel = "Local";
    public const string EmailChannel = "Email";
    public const string RecordedStatus = "Recorded";
    public const string PendingStatus = "Pending";

    private NotificationDelivery() { }

    public NotificationDelivery(
        Guid id, string consumerName, Guid eventId, string eventType, string recipientType, Guid recipientId, string template,
        string aggregateType, Guid aggregateId, DateTime createdAtUtc, bool byEmail = false, string? correlationId = null,
        string? recipientRole = null)
    {
        Id = id;
        ConsumerName = consumerName;
        EventId = eventId;
        EventType = eventType;
        RecipientType = recipientType;
        RecipientId = recipientId;
        Template = template;
        AggregateType = aggregateType;
        AggregateId = aggregateId;
        Channel = byEmail ? EmailChannel : LocalChannel;
        Status = byEmail ? PendingStatus : RecordedStatus;
        CreatedAtUtc = createdAtUtc;
        NextAttemptAtUtc = byEmail ? createdAtUtc : null;
        CorrelationId = correlationId;
        RecipientRole = recipientRole;
    }

    public Guid Id { get; private set; }
    public string ConsumerName { get; private set; } = string.Empty;
    public Guid EventId { get; private set; }
    public string EventType { get; private set; } = string.Empty;
    public string RecipientType { get; private set; } = string.Empty;
    public Guid RecipientId { get; private set; }

    /// <summary>Role of a group delivery and of the member deliveries that replace it.</summary>
    public string? RecipientRole { get; private set; }
    public string Template { get; private set; } = string.Empty;
    public string AggregateType { get; private set; } = string.Empty;
    public Guid AggregateId { get; private set; }
    public string Channel { get; private set; } = string.Empty;
    public string Status { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }
    public string? CorrelationId { get; private set; }
    public int AttemptCount { get; private set; }

    /// <summary>When the next attempt is due; <c>null</c> once the delivery ended or for a local one.</summary>
    public DateTime? NextAttemptAtUtc { get; private set; }
    public string? ClaimOwner { get; private set; }
    public DateTime? ClaimExpiresAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }
    public string? LastFailureCode { get; private set; }

    /// <summary>Delivery of the same notification for one member of this role group.</summary>
    public NotificationDelivery ForMember(Guid userId, DateTime atUtc) => new(
        Guid.NewGuid(), ConsumerName, EventId, EventType, "User", userId, Template, AggregateType, AggregateId, atUtc, byEmail: true, CorrelationId, RecipientRole);

    public void Claim(string owner, DateTime expiresAtUtc)
    {
        AttemptCount++;
        ClaimOwner = owner;
        ClaimExpiresAtUtc = expiresAtUtc;
    }

    public void Complete(string status, string? failureCode, DateTime atUtc)
    {
        Status = status;
        LastFailureCode = failureCode;
        CompletedAtUtc = atUtc;
        NextAttemptAtUtc = null;
        ClaimOwner = null;
        ClaimExpiresAtUtc = null;
    }

    public void Reschedule(string failureCode, DateTime nextAttemptAtUtc)
    {
        LastFailureCode = failureCode;
        NextAttemptAtUtc = nextAttemptAtUtc;
        ClaimOwner = null;
        ClaimExpiresAtUtc = null;
    }
}
