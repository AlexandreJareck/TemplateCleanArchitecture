using Microsoft.Extensions.Logging.Abstractions;
using Template.Application.Features.Email;
using Template.Application.Interfaces;
using Template.Application.Interfaces.Email;

namespace Template.Unit.Tests.ApplicationTests.Features.Procurement;

/// <summary>In-memory e-mail queue and sender. Synthetic data only.</summary>
internal sealed partial class ProcurementTestDoubles
{
    public static readonly EmailRetryPolicy EmailPolicy = new(3, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(3));

    public FakeEmailQueue EmailQueue { get; } = new();
    public FakeEmailSender Email { get; } = new();
    public FakeRecipients Recipients { get; } = new();
    public Access.AccessTestDoubles.FakeAccessLinks AccessLinks { get; } = new();
    public ApplicationLinks Links { get; set; } = new(new Uri("https://app.example.test/procurement/"));

    public EmailDeliveryProcessor EmailDeliveries() =>
        new(EmailQueue, Email, Rfqs, Orders, SupplierEntities, Approvals, ReportJobs, Recipients, AccessLinks, new Access.AccessTestDoubles.FakeAccessLinkTokens(), Links, Storage, NewWriter(), EmailQueue, NullLogger<EmailDeliveryProcessor>.Instance);

    internal sealed class FakeEmailQueue : IEmailDeliveryQueue, IInboundCorrelation
    {
        private EmailDelivery? next;

        public (EmailDeliveryStatus Status, string? FailureCode)? Completed { get; private set; }
        public (string FailureCode, DateTime NextAttemptAtUtc)? Rescheduled { get; private set; }
        public string? Adopted { get; private set; }
        public bool LeaseLost { get; set; }
        public IReadOnlyCollection<Guid>? Members { get; private set; }

        public void Enqueue(
            string template, Guid recipientId, string aggregateType, Guid aggregateId, int attempt = 1, string recipientType = "Supplier", string? role = null)
        {
            next = new EmailDelivery(Guid.NewGuid(), template, recipientId, aggregateType, aggregateId, attempt, "trace-email", recipientType, role);
            (Completed, Rescheduled, Members) = (null, null, null);
        }

        public Task<EmailDelivery?> ClaimNextAsync(string owner, DateTime nowUtc, TimeSpan leaseDuration, CancellationToken cancellationToken)
        {
            var claimed = next;
            next = null;
            return Task.FromResult(claimed);
        }

        public Task<bool> CompleteAsync(
            Guid id, string owner, EmailDeliveryStatus status, string? failureCode, DateTime nowUtc, CancellationToken cancellationToken)
        {
            if (!LeaseLost)
                Completed = (status, failureCode);
            return Task.FromResult(!LeaseLost);
        }

        public Task<bool> DistributeAsync(
            Guid id, string owner, IReadOnlyCollection<Guid> memberIds, DateTime nowUtc, CancellationToken cancellationToken)
        {
            if (!LeaseLost)
                (Members, Completed) = (memberIds, (EmailDeliveryStatus.Distributed, null));
            return Task.FromResult(!LeaseLost);
        }

        public Task RescheduleAsync(Guid id, string owner, string failureCode, DateTime nextAttemptAtUtc, CancellationToken cancellationToken)
        {
            Rescheduled = (failureCode, nextAttemptAtUtc);
            return Task.CompletedTask;
        }

        public void Adopt(string correlationId) => Adopted = correlationId;
    }

    internal sealed class FakeRecipients : IInternalRecipients
    {
        public Dictionary<Guid, InternalRecipient> Users { get; } = [];
        public Dictionary<string, List<Guid>> Roles { get; } = [];

        public void Add(Guid id, string name, string? email = "user@example.invalid", bool isActive = true) =>
            Users[id] = new InternalRecipient(id, name, email, isActive);

        public Task<InternalRecipient?> FindAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(Users.GetValueOrDefault(userId));

        public Task<IReadOnlyList<Guid>> ListActiveMembersAsync(string role, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>(Roles.GetValueOrDefault(role) ?? []);
    }

    internal sealed class FakeEmailSender : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = [];
        public EmailDeliveryException? Failure { get; set; }
        public bool IsEnabled { get; set; } = true;

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            if (Failure is not null)
                throw Failure;
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }
}
