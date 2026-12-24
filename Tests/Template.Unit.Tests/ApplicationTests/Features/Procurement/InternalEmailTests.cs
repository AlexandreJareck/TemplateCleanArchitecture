using Shouldly;
using Template.Application.Features.Approvals;
using Template.Application.Features.Email;
using Template.Application.Interfaces.Email;
using Template.Application.Interfaces.Messaging;
using Template.Application.Messaging.Procurement;
using Template.Application.Security;
using Template.Application.Services.Procurement;
using Template.Application.Workflow;
using Template.Domain.Approvals;
using Template.Domain.Reporting;
using Template.Unit.Tests.ApplicationTests.Features.Reporting;

namespace Template.Unit.Tests.ApplicationTests.Features.Procurement;

/// <summary>APR-018: e-mails to the people of the company about an approval.</summary>
public sealed partial class ApprovalHandlerTests
{
    [Theory]
    [InlineData(RfqNotificationPlanner.ApprovalAssignedTemplate, "Aprovação pendente")]
    [InlineData(RfqNotificationPlanner.ApprovalReminderTemplate, "Lembrete de aprovação")]
    [InlineData(RfqNotificationPlanner.ApprovalEscalatedTemplate, "Aprovação escalada")]
    public async Task T_APR_018_a_TheAssignee_ReadsWhatToDecide_AndUntilWhen(string template, string subject)
    {
        var instance = await AssignedInstanceAsync();
        Doubles.Recipients.Add(Manager.Id, "Ana <Gestora>", "ana@example.invalid");

        (await DeliverAsync(template, Manager.Id, instance.Id)).ShouldBe(EmailDeliveryOutcome.Sent);

        var message = Doubles.Email.Sent.ShouldHaveSingleItem();
        message.RecipientAddress.ShouldBe("ana@example.invalid");
        message.Subject.ShouldBe($"{subject}: {instance.RequisitionNumber}");
        message.TextBody.ShouldContain("BRL 16.200,00");
        message.TextBody.ShouldContain("Nível: 1 de 2");
        message.TextBody.ShouldContain("Decidir até:");
        message.TextBody.ShouldContain($"https://app.example.test/procurement/approvals/{instance.Id}");
        message.HtmlBody.ShouldContain($"href=\"https://app.example.test/procurement/approvals/{instance.Id}\"");
        message.HtmlBody.ShouldContain("Ana &lt;Gestora&gt;");
    }

    [Fact]
    public async Task T_APR_018_b_ADecidedOrDelegatedStep_NoLongerAsksForADecision()
    {
        var instance = await AssignedInstanceAsync();
        Doubles.Recipients.Add(Manager.Id, "Manager");
        Doubles.Recipients.Add(Head.Id, "Head");

        // Somebody else is responsible, and an unknown approval has no reader.
        (await DeliverAsync(RfqNotificationPlanner.ApprovalAssignedTemplate, Head.Id, instance.Id)).ShouldBe(EmailDeliveryOutcome.Skipped);
        (await DeliverAsync(RfqNotificationPlanner.ApprovalAssignedTemplate, Manager.Id, Guid.NewGuid())).ShouldBe(EmailDeliveryOutcome.Skipped);
        (await DecideAsync(instance, 1, Manager, "Approved")).IsSuccess.ShouldBeTrue();
        (await DeliverAsync(RfqNotificationPlanner.ApprovalReminderTemplate, Manager.Id, instance.Id)).ShouldBe(EmailDeliveryOutcome.Skipped);

        Doubles.EmailQueue.Completed.ShouldBe((EmailDeliveryStatus.Skipped, EmailFailureCodes.Obsolete));
        Doubles.Email.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task T_APR_018_c_AnInternalUserWithoutAnAddress_OrBlocked_IsSkipped()
    {
        var instance = await AssignedInstanceAsync();
        foreach (var prepare in new Action[]
                 {
                     () => { },
                     () => Doubles.Recipients.Add(Manager.Id, "Manager", email: null),
                     () => Doubles.Recipients.Add(Manager.Id, "Manager", isActive: false)
                 })
        {
            prepare();
            (await DeliverAsync(RfqNotificationPlanner.ApprovalAssignedTemplate, Manager.Id, instance.Id)).ShouldBe(EmailDeliveryOutcome.Skipped);
            Doubles.EmailQueue.Completed.ShouldBe((EmailDeliveryStatus.Skipped, EmailFailureCodes.MissingAddress));
        }

        Doubles.Email.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task T_APR_018_d_ARoleGroup_BecomesOneMessageForEachMemberWhoMayDecide()
    {
        var instance = await AssignedInstanceAsync();
        const string role = SeededRoles.ProcurementManager;
        await Doubles.ApprovalActivities().ProcessTimerAsync(
            Timer(instance.AwardId, ApprovalWorkflowTimer.Deadline, instance.CurrentStep!.DueAtUtc!.Value), default);
        instance.CurrentStep!.AssigneeRole.ShouldBe(role);
        Doubles.Recipients.Add(ProcurementManager.Id, "Procurement");

        // Without a member nobody would know about the pending decision.
        (await DeliverRoleAsync(instance, role)).ShouldBe(EmailDeliveryOutcome.Failed);
        Doubles.EmailQueue.Completed.ShouldBe((EmailDeliveryStatus.Failed, EmailFailureCodes.MissingAddress));

        Doubles.Recipients.Roles[role] = [ProcurementManager.Id, Finance.Id];
        (await DeliverRoleAsync(instance, role)).ShouldBe(EmailDeliveryOutcome.Distributed);
        Doubles.EmailQueue.Members.ShouldBe([ProcurementManager.Id, Finance.Id]);
        Doubles.Email.Sent.ShouldBeEmpty();

        // The message of a member carries the role, so a step that moved to another role skips it.
        (await DeliverAsync(RfqNotificationPlanner.ApprovalEscalatedTemplate, ProcurementManager.Id, instance.Id, role)).ShouldBe(EmailDeliveryOutcome.Sent);
        (await DeliverAsync(RfqNotificationPlanner.ApprovalEscalatedTemplate, ProcurementManager.Id, instance.Id, "Another")).ShouldBe(EmailDeliveryOutcome.Skipped);
        (await DeliverRoleAsync(instance, "Another")).ShouldBe(EmailDeliveryOutcome.Skipped);
        (await DeliverRoleAsync(instance, null)).ShouldBe(EmailDeliveryOutcome.Skipped);

        Doubles.EmailQueue.LeaseLost = true;
        (await DeliverRoleAsync(instance, role)).ShouldBe(EmailDeliveryOutcome.None);
        Doubles.EmailQueue.Members.ShouldBeNull();
    }

    [Fact]
    public async Task T_APR_018_e_TheOutcome_ReachesRequesterAndBuyer_WithoutTheReason()
    {
        var instance = await AssignedInstanceAsync();
        (await DecideAsync(instance, 1, Manager, "Rejected", reason: Reason)).IsSuccess.ShouldBeTrue();
        await Doubles.ApprovalActivities().FinalizeAsync(Request(instance.AwardId), default);
        var rejected = Doubles.Outbox.Events.Last(envelope => envelope.EventType == "procurement.approval.rejected");

        var requests = await PlannedAsync(rejected, enabled: true);
        var buyer = instance.SubmittedBy.ShouldNotBeNull();
        requests.Select(request => request.RecipientId).ShouldBe([instance.RequesterId, buyer]);
        requests.ShouldAllBe(request => request.Channel == NotificationChannel.Email);
        (await PlannedAsync(rejected, enabled: false)).ShouldHaveSingleItem().Channel.ShouldBe(NotificationChannel.Local);
        // An approval that is not in the database still warns the requester.
        (await PlannedAsync(rejected with { AggregateId = Guid.NewGuid() }, enabled: true)).ShouldHaveSingleItem();

        Doubles.Recipients.Add(buyer, "Buyer");
        Doubles.Links = new ApplicationLinks(null);
        (await DeliverAsync(RfqNotificationPlanner.ApprovalRejectedTemplate, buyer, instance.Id)).ShouldBe(EmailDeliveryOutcome.Sent);
        var message = Doubles.Email.Sent.ShouldHaveSingleItem();
        message.Subject.ShouldBe($"Compra recusada: {instance.RequisitionNumber}");
        message.TextBody.ShouldNotContain(Reason);
        message.HtmlBody.ShouldNotContain("href");
        (await DeliverAsync(RfqNotificationPlanner.ApprovalApprovedTemplate, buyer, instance.Id)).ShouldBe(EmailDeliveryOutcome.Skipped);
    }

    [Fact]
    public async Task EveryApprovalTemplate_HasAMessage_AndAnotherOneIsRefused()
    {
        var instance = await AssignedInstanceAsync();
        var context = EmailTemplates.Internal("Org", "America/Sao_Paulo", "Ana");
        EmailTemplates.Approval(RfqNotificationPlanner.ApprovalApprovedTemplate, instance, context, null).Subject.ShouldStartWith("Compra aprovada");
        EmailTemplates.Approval(RfqNotificationPlanner.ApprovalExpiredTemplate, instance, context, null).Subject.ShouldStartWith("Aprovação expirada");
        Should.Throw<ArgumentOutOfRangeException>(() => EmailTemplates.Approval(RfqNotificationPlanner.InvitationTemplate, instance, context, null));
    }

    private Task<EmailDeliveryOutcome> DeliverAsync(string template, Guid user, Guid approval, string? role = null) =>
        ProcessAsync(template, user, approval, RfqNotificationPlanner.UserRecipient, role);

    private Task<EmailDeliveryOutcome> DeliverRoleAsync(ApprovalInstance instance, string? role) =>
        ProcessAsync(RfqNotificationPlanner.ApprovalEscalatedTemplate, RfqNotificationPlanner.RoleGroupRecipientId, instance.Id, RfqNotificationPlanner.RoleRecipient, role);

    private Task<EmailDeliveryOutcome> ProcessAsync(string template, Guid recipient, Guid approval, string recipientType, string? role)
    {
        Doubles.EmailQueue.Enqueue(template, recipient, nameof(ApprovalInstance), approval, 1, recipientType, role);
        return Doubles.EmailDeliveries().ProcessNextAsync("unit-worker", ProcurementTestDoubles.EmailPolicy, default);
    }

    private async Task<IReadOnlyList<NotificationRequest>> PlannedAsync(IntegrationEventEnvelope envelope, bool enabled)
    {
        var store = new Notifications();
        Doubles.Email.IsEnabled = enabled;
        var handler = new ProcurementIntegrationEventHandler(null!, store, null!, null!, Doubles.Email, Doubles.Approvals, Doubles.Clock);
        (await handler.HandleAsync(ProcurementConsumers.Notification, envelope, default)).ShouldBe(InboxApplyResult.Applied);
        return store.Requests;
    }

    private sealed class Notifications : INotificationDeliveryStore
    {
        public IReadOnlyList<NotificationRequest> Requests { get; private set; } = [];

        public Task<InboxApplyResult> DeliverOnceAsync(
            string consumerName, IntegrationEventEnvelope envelope, IReadOnlyList<NotificationRequest> requests, DateTime processedAtUtc,
            CancellationToken cancellationToken)
        {
            Requests = requests;
            return Task.FromResult(InboxApplyResult.Applied);
        }
    }
}

/// <summary>RPT-010: the requester of a report reads that it is ready or failed.</summary>
public sealed class ReportEmailTests
{
    private const string Worker = "unit-worker";
    private readonly ReportingTestDoubles reporting = new();

    private ProcurementTestDoubles Doubles => reporting.Procurement;

    [Fact]
    public async Task T_RPT_010_a_AReport_IsAnnouncedOnlyWhileItsStateStands()
    {
        var reader = Guid.NewGuid();
        Doubles.Recipients.Add(reader, "Ana");
        foreach (var type in Enum.GetValues<ReportType>().Where(type => type != ReportType.PurchaseOrderPdf))
        {
            var ready = Job(type, reader);
            ready.Complete(Worker, Guid.NewGuid(), "report.bin", 10, ReportPolicy.V1, Doubles.Clock.UtcNow).ShouldBeNull();
            (await DeliverAsync(RfqNotificationPlanner.ReportReadyTemplate, reader, ready.Id)).ShouldBe(EmailDeliveryOutcome.Sent);
            Doubles.Email.Sent.Last().Subject.ShouldStartWith("Relatório pronto: ");
            Doubles.Email.Sent.Last().TextBody.ShouldContain("Disponível até:");
            Doubles.Email.Sent.Last().TextBody.ShouldContain("https://app.example.test/procurement/reports");
            (await DeliverAsync(RfqNotificationPlanner.ReportFailedTemplate, reader, ready.Id)).ShouldBe(EmailDeliveryOutcome.Skipped);
        }

        (await DeliverAsync(RfqNotificationPlanner.ReportReadyTemplate, reader, Guid.NewGuid())).ShouldBe(EmailDeliveryOutcome.Skipped);
        var failed = Job(ReportType.RequisitionPdf, reader);
        failed.FailAttempt(Worker, ReportFailureCodes.Timeout, transient: false, ReportPolicy.V1, Doubles.Clock.UtcNow);
        failed.Status.ShouldBe(ReportJobStatus.Failed);
        (await DeliverAsync(RfqNotificationPlanner.ReportFailedTemplate, reader, failed.Id)).ShouldBe(EmailDeliveryOutcome.Sent);
        Doubles.Email.Sent.Last().Subject.ShouldBe("Relatório não gerado: Requisição de compra (PDF)");
        Doubles.Email.Sent.Last().TextBody.ShouldNotContain("Disponível até:");
    }

    [Fact]
    public async Task AnOrderDocument_IsNotAReportOfItsReader()
    {
        var reader = Guid.NewGuid();
        Doubles.Recipients.Add(reader, "Ana");
        var job = Job(ReportType.PurchaseOrderPdf, reader);
        job.Complete(Worker, Guid.NewGuid(), "order.pdf", 10, ReportPolicy.V1, Doubles.Clock.UtcNow).ShouldBeNull();
        (await DeliverAsync(RfqNotificationPlanner.ReportReadyTemplate, reader, job.Id)).ShouldBe(EmailDeliveryOutcome.Skipped);
        Should.Throw<ArgumentOutOfRangeException>(() => EmailTemplates.Report(job, EmailTemplates.Internal("Org", "UTC", "Ana"), null));
    }

    private Task<EmailDeliveryOutcome> DeliverAsync(string template, Guid user, Guid job)
    {
        Doubles.EmailQueue.Enqueue(template, user, nameof(ReportJob), job, 1, RfqNotificationPlanner.UserRecipient);
        return Doubles.EmailDeliveries().ProcessNextAsync(Worker, ProcurementTestDoubles.EmailPolicy, default);
    }

    private ReportJob Job(ReportType type, Guid requestedBy)
    {
        var now = Doubles.Clock.UtcNow;
        var job = ReportJob.Request(Guid.NewGuid(), type, requestedBy, "{}", new string('a', ReportJob.ParametersHashLength), now, "America/Sao_Paulo", ReportPolicy.V1, now).Job!;
        Doubles.ReportJobs.Add(job);
        job.Claim(Worker, ReportPolicy.V1, now).Claimed.ShouldBeTrue();
        return job;
    }
}
