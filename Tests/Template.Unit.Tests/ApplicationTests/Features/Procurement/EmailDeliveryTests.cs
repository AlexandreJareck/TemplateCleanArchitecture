using Shouldly;
using Template.Application.Features.Email;
using Template.Application.Features.Sourcing;
using Template.Application.Features.Purchasing;
using Template.Application.Interfaces.Email;
using Template.Application.Messaging.Procurement;
using Template.Domain.Auditing;
using Template.Domain.Purchasing;
using Template.Domain.Sourcing;
using Template.Domain.Suppliers;
using Template.Unit.Tests.ApplicationTests.Features.Reporting;

namespace Template.Unit.Tests.ApplicationTests.Features.Procurement;

/// <summary>SRC-022: the e-mail of a quotation and the outcome of each delivery attempt.</summary>
public sealed class EmailDeliveryTests
{
    private readonly ReportingTestDoubles reporting = new();

    private ProcurementTestDoubles Doubles => reporting.Procurement;

    [Fact]
    public async Task Invitation_ReachesTheFirstContactWithAnAddress_AndNeverShowsInternalData()
    {
        var rfq = await PublishedAsync();
        var supplier = AddSupplier(rfq.Invitations.First().SupplierId, "BR", "Fornecedor <Azul> & Cia",
            new ContactInput(null, "Sem Endereço", null, "+55 11 0000-0000", null), new ContactInput(null, "Contato Azul", "azul@example.invalid", null, null));
        Enqueue(rfq, supplier);

        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.Sent);

        var message = Doubles.Email.Sent.ShouldHaveSingleItem();
        (message.RecipientName, message.RecipientAddress).ShouldBe(("Contato Azul", "azul@example.invalid"));
        message.Subject.ShouldBe($"Convite para cotação {rfq.Number}");
        message.Attachments.ShouldBeEmpty();
        // 2027-03-04 13:00 UTC on the organization calendar.
        message.TextBody.ShouldContain("04/03/2027 10:00 (UTC-03:00)");
        message.TextBody.ShouldContain(rfq.Lines.First().Description);
        message.HtmlBody.ShouldContain("Fornecedor &lt;Azul&gt; &amp; Cia");
        message.HtmlBody.ShouldNotContain("<Azul>");
        foreach (var hidden in rfq.Invitations.Skip(1).Select(invitation => invitation.SupplierLegalName).Append(rfq.RequisitionNumber)
                     .Append(rfq.RequisitionEstimatedTotal.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)))
            message.TextBody.ShouldNotContain(hidden);
        Doubles.EmailQueue.Completed.ShouldBe((EmailDeliveryStatus.Sent, null));
        Doubles.EmailQueue.Adopted.ShouldBe("trace-email");
        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.None);
    }

    [Theory]
    [InlineData(RfqNotificationPlanner.InvitationTemplate, "Invitation to quote")]
    [InlineData(RfqNotificationPlanner.DeadlineExtendedTemplate, "New deadline for quotation")]
    [InlineData(RfqNotificationPlanner.ReminderTemplate, "Reminder of quotation")]
    public async Task ASupplierAbroad_ReadsEnglish(string template, string subject)
    {
        var rfq = await PublishedAsync();
        Enqueue(rfq, AddSupplier(Guid.NewGuid(), "US", "Blue LLC", Contact), template);

        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.Sent);

        var message = Doubles.Email.Sent.ShouldHaveSingleItem();
        message.Subject.ShouldBe($"{subject} {rfq.Number}");
        message.TextBody.ShouldContain("Answer by: 4 March 2027 10:00 (UTC-03:00)");
        message.HtmlBody.ShouldContain("lang=\"en\"");
    }

    [Theory]
    [InlineData(RfqNotificationPlanner.DeadlineExtendedTemplate, "Novo prazo da cotação")]
    [InlineData(RfqNotificationPlanner.ReminderTemplate, "Lembrete da cotação")]
    public async Task ASupplierInBrazil_ReadsPortuguese(string template, string subject)
    {
        var rfq = await PublishedAsync();
        Enqueue(rfq, AddSupplier(Guid.NewGuid(), "BR", "Azul Ltda", Contact), template);

        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.Sent);

        Doubles.Email.Sent.Single().Subject.ShouldBe($"{subject} {rfq.Number}");
    }

    [Fact]
    public async Task AnUnknownTemplate_IsNotAQuotationMessage()
    {
        var rfq = await PublishedAsync();
        EmailTemplates.Supports("approvals.approved.v1").ShouldBeFalse();
        Should.Throw<ArgumentOutOfRangeException>(() =>
            EmailTemplates.Quotation("approvals.approved.v1", rfq, new EmailContext("Org", "America/Sao_Paulo", "A", "B", "BR")));
    }

    [Fact]
    public async Task AQuotationThatNoLongerAcceptsAnswers_IsNotAnnounced()
    {
        var rfq = await PublishedAsync();
        var supplier = AddSupplier(Guid.NewGuid(), "BR", "Azul Ltda", Contact);
        Enqueue(rfq, supplier);
        Doubles.Clock.UtcNow = rfq.DeadlineUtc!.Value;
        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.Skipped);
        Doubles.EmailQueue.Completed.ShouldBe((EmailDeliveryStatus.Skipped, EmailFailureCodes.Obsolete));

        Doubles.EmailQueue.Enqueue(RfqNotificationPlanner.InvitationTemplate, supplier, nameof(RequestForQuotation), Guid.NewGuid());
        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.Skipped);
        Doubles.Email.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task ATransientFailure_WaitsLongerEachTime_AndFailsAfterTheLastAttempt()
    {
        var rfq = await PublishedAsync();
        var supplier = AddSupplier(Guid.NewGuid(), "BR", "Azul Ltda", Contact);
        Doubles.Email.Failure = new EmailDeliveryException(EmailFailureCodes.Unavailable, isTransient: true);

        Enqueue(rfq, supplier, attempt: 1);
        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.Retrying);
        Doubles.EmailQueue.Rescheduled.ShouldBe((EmailFailureCodes.Unavailable, Doubles.Clock.UtcNow.AddMinutes(1)));
        Enqueue(rfq, supplier, attempt: 2);
        await ProcessAsync();
        Doubles.EmailQueue.Rescheduled!.Value.NextAttemptAtUtc.ShouldBe(Doubles.Clock.UtcNow.AddMinutes(2));
        Enqueue(rfq, supplier, attempt: 3);
        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.Failed);
        Doubles.EmailQueue.Completed.ShouldBe((EmailDeliveryStatus.Failed, EmailFailureCodes.Unavailable));

        // Attempts that ended the process are counted by the claim, so a harmful delivery cannot repeat forever.
        Doubles.Email.Failure = null;
        Enqueue(rfq, supplier, attempt: 4);
        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.Failed);
        Doubles.EmailQueue.Completed!.Value.FailureCode.ShouldBe(EmailFailureCodes.Unexpected);
        Doubles.Email.Sent.ShouldBeEmpty();
        ProcurementTestDoubles.EmailPolicy.DelayAfter(20).ShouldBe(TimeSpan.FromMinutes(3));
    }

    [Fact]
    public async Task APermanentFailure_EndsAtTheFirstAttempt()
    {
        var rfq = await PublishedAsync();
        Doubles.Email.Failure = new EmailDeliveryException(EmailFailureCodes.Rejected, isTransient: false);
        Enqueue(rfq, AddSupplier(Guid.NewGuid(), "BR", "Azul Ltda", Contact));
        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.Failed);
        Doubles.EmailQueue.Completed.ShouldBe((EmailDeliveryStatus.Failed, EmailFailureCodes.Rejected));

        // An unknown supplier has no address either.
        Enqueue(rfq, Guid.NewGuid());
        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.Failed);
        Doubles.EmailQueue.Completed.ShouldBe((EmailDeliveryStatus.Failed, EmailFailureCodes.MissingAddress));
    }

    [Fact]
    public async Task ALostLease_RecordsNothing()
    {
        var rfq = await PublishedAsync();
        Enqueue(rfq, AddSupplier(Guid.NewGuid(), "BR", "Azul Ltda", Contact));
        Doubles.EmailQueue.LeaseLost = true;
        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.None);
        Doubles.EmailQueue.Completed.ShouldBeNull();
    }

    [Fact]
    public async Task TheDefaultSender_IsDisabledAndRefusesMessages()
    {
        var sender = new DisabledEmailSender();
        sender.IsEnabled.ShouldBeFalse();
        (await Should.ThrowAsync<EmailDeliveryException>(() => sender.SendAsync(new EmailMessage(Guid.NewGuid(), "", "", "", "", "", []), default)))
            .FailureCode.ShouldBe(EmailFailureCodes.Disabled);
    }

    private static ContactInput Contact => new(null, "Synthetic Contact", "contact@example.invalid", null, null);

    private Task<EmailDeliveryOutcome> ProcessAsync() =>
        Doubles.EmailDeliveries().ProcessNextAsync("unit-worker", ProcurementTestDoubles.EmailPolicy, default);

    private void Enqueue(RequestForQuotation rfq, Guid supplier, string template = RfqNotificationPlanner.InvitationTemplate, int attempt = 1) =>
        Doubles.EmailQueue.Enqueue(template, supplier, nameof(RequestForQuotation), rfq.Id, attempt);

    private async Task<RequestForQuotation> PublishedAsync()
    {
        var requisition = await reporting.SubmittedRequisitionAsync();
        Doubles.ActAs(reporting.Buyer);
        (await Doubles.RfqCommands().Handle(new CreateRfqCommand(requisition.Id, null), default)).IsSuccess.ShouldBeTrue();
        var rfq = Doubles.Rfqs.Items.Single(item => item.RequisitionId == requisition.Id);
        foreach (var name in new[] { "Invited Alpha", "Invited Beta", "Invited Gamma" })
            (await Doubles.RfqCommands().Handle(new InviteSupplierCommand(rfq.Id, rfq.Version, Doubles.Suppliers.AddActive(name).SupplierId), default))
                .IsSuccess.ShouldBeTrue();
        (await Doubles.RfqCommands().Handle(new PublishRfqCommand(rfq.Id, rfq.Version, ProcurementTestDoubles.Now.AddDays(3), null), default)).IsSuccess.ShouldBeTrue();
        Doubles.ActAsSystem();
        return rfq;
    }

    private Guid AddSupplier(Guid id, string country, string legalName, params ContactInput[] contacts)
    {
        var supplier = Supplier.CreateDraft(id, legalName, null, country, country == "BR" ? "11222333000181" : "US-94-0000001", null, ProcurementTestDoubles.Now).Supplier!;
        supplier.ReplaceContacts(contacts, ProcurementTestDoubles.Now).ShouldBeNull();
        Doubles.SupplierEntities.Add(supplier);
        return id;
    }
}

/// <summary>PUR-007: the e-mail of an issued order ends together with the order's notification status.</summary>
public sealed partial class PurchasingHandlerTests
{
    [Fact]
    public async Task T_PUR_007_c_AQueuedEmail_KeepsTheOrderPending_UntilTheDeliveryEnds()
    {
        var order = await WithQueuedEmailAsync();
        order.NotificationStatus.ShouldBe(PurchaseOrderNotificationStatus.Pending);

        (await DeliverEmailAsync(order)).ShouldBe(EmailDeliveryOutcome.Sent);

        var message = Doubles.Email.Sent.ShouldHaveSingleItem();
        message.Subject.ShouldBe($"Pedido de compra {order.Number}");
        message.TextBody.ShouldContain(Address);
        var attachment = message.Attachments.ShouldHaveSingleItem();
        (attachment.FileName, attachment.MediaType).ShouldBe(($"{order.Number}.pdf", "application/pdf"));
        attachment.Content.ToArray().ShouldBe("%PDF-1.7 synthetic"u8.ToArray());
        order.NotificationStatus.ShouldBe(PurchaseOrderNotificationStatus.Sent);
        Doubles.Audit.Records.Last().Action.ShouldBe(PurchasingAudit.NotificationSent);

        // A repeated delivery of an order already notified sends nothing.
        (await DeliverEmailAsync(order)).ShouldBe(EmailDeliveryOutcome.Skipped);
        Doubles.Email.Sent.Count.ShouldBe(1);
    }

    [Fact]
    public async Task T_PUR_007_d_AFailedEmail_IsVisibleAndRetryable_AndACancelledOrderIsNotAnnounced()
    {
        var order = await WithQueuedEmailAsync();
        Doubles.Email.Failure = new EmailDeliveryException(EmailFailureCodes.Unavailable, isTransient: true);
        (await DeliverEmailAsync(order)).ShouldBe(EmailDeliveryOutcome.Retrying);
        order.NotificationStatus.ShouldBe(PurchaseOrderNotificationStatus.Pending);
        (await DeliverEmailAsync(order, attempt: 3)).ShouldBe(EmailDeliveryOutcome.Failed);
        (order.NotificationStatus, order.NotificationFailureCode).ShouldBe((PurchaseOrderNotificationStatus.Failed, EmailFailureCodes.Unavailable));
        AuditRecord failed = Doubles.Audit.Records.Last();
        failed.Action.ShouldBe(PurchasingAudit.NotificationFailed);

        (await AsBuyer(handlers => handlers.Handle(new RetryPurchaseOrderNotificationCommand(order.Id, order.Version), default))).IsSuccess.ShouldBeTrue();
        Doubles.Storage.UnavailableOnRead = true;
        (await DeliverEmailAsync(order)).ShouldBe(EmailDeliveryOutcome.Retrying);
        Doubles.EmailQueue.Rescheduled!.Value.FailureCode.ShouldBe(EmailFailureCodes.AttachmentUnavailable);
        Doubles.Storage.UnavailableOnRead = false;
        Doubles.Storage.Objects[order.DocumentFileId!.Value] = new byte[EmailDeliveryProcessor.MaxAttachmentBytes + 1];
        (await DeliverEmailAsync(order)).ShouldBe(EmailDeliveryOutcome.Failed);
        order.NotificationFailureCode.ShouldBe(EmailFailureCodes.Rejected);

        (await AsBuyer(handlers => handlers.Handle(new RetryPurchaseOrderNotificationCommand(order.Id, order.Version), default))).IsSuccess.ShouldBeTrue();
        (await AsManager(handlers => handlers.Handle(new CancelPurchaseOrderCommand(order.Id, order.Version, "Synthetic cancellation reason"), default)))
            .IsSuccess.ShouldBeTrue();
        (await DeliverEmailAsync(order)).ShouldBe(EmailDeliveryOutcome.Skipped);
        Doubles.Email.Sent.ShouldBeEmpty();
    }

    private Task<EmailDeliveryOutcome> DeliverEmailAsync(PurchaseOrder order, int attempt = 1)
    {
        Doubles.EmailQueue.Enqueue(PurchasingAudit.SupplierNotificationTemplate, order.SupplierId, nameof(PurchaseOrder), order.Id, attempt);
        return Doubles.EmailDeliveries().ProcessNextAsync("unit-worker", ProcurementTestDoubles.EmailPolicy, default);
    }

    private async Task<PurchaseOrder> WithQueuedEmailAsync()
    {
        Doubles.Notifier.Queues = true;
        var order = await IssuedAsync();
        var file = Guid.NewGuid();
        Doubles.Storage.Objects[file] = "%PDF-1.7 synthetic"u8.ToArray();
        var job = Doubles.ReportJobs.Items.Single(item => item.Id == order.DocumentJobId);
        Complete(job, file);
        var ready = ProcurementIntegrationEventContract.FromDomainEvent(
            new Template.Domain.Reporting.ReportReady(ProcurementTestDoubles.Now, job.Id, job.ReportType, job.RequestedBy, file), "unit");
        (await Doubles.PurchasingEvents().HandleAsync(ready, default)).ShouldBe(Template.Application.Interfaces.Messaging.InboxApplyResult.Applied);
        await Doubles.PurchasingEvents().HandleAsync(
            Doubles.Outbox.Events.Last(envelope => envelope.EventType == "procurement.purchase-order.notification-requested"), default);
        return order;
    }
}
