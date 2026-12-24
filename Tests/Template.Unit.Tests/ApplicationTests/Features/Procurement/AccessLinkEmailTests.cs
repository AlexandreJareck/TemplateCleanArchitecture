using System.Text.RegularExpressions;
using Shouldly;
using Template.Application.Features.Access.Links;
using Template.Application.Features.Email;
using Template.Application.Interfaces.Email;
using Template.Domain.Access;
using Template.Unit.Tests.ApplicationTests.Features.Access;
using Template.Unit.Tests.ApplicationTests.Features.Reporting;

namespace Template.Unit.Tests.ApplicationTests.Features.Procurement;

/// <summary>SEC-011: the token of an access link exists only in the message.</summary>
public sealed class AccessLinkEmailTests
{
    private readonly ReportingTestDoubles reporting = new();
    private readonly Guid user = Guid.NewGuid();

    private ProcurementTestDoubles Doubles => reporting.Procurement;

    [Theory]
    [InlineData(AccessLinkPurpose.FirstAccess, "Crie a sua senha de acesso", "Criar senha")]
    [InlineData(AccessLinkPurpose.PasswordReset, "Redefinição de senha", "Escolher nova senha")]
    public async Task TheMessageCarriesTheToken_AndOnlyItsHashIsStored(AccessLinkPurpose purpose, string subject, string label)
    {
        var link = Request(purpose);
        Enqueue(link);

        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.Sent);

        var message = Doubles.Email.Sent.ShouldHaveSingleItem();
        message.Subject.ShouldBe(subject);
        message.TextBody.ShouldContain(label);
        var token = Token(message);
        link.TokenHash.ShouldBe(AccessTestDoubles.FakeTokens.Hash(token));
        link.IsUsable(AccessTestDoubles.Sha('s'), Doubles.Clock.UtcNow).ShouldBeTrue();
        message.HtmlBody.ShouldContain($"https://app.example.test/procurement/access#{token}");
    }

    [Fact]
    public async Task ARepeatedAttempt_SendsANewToken()
    {
        var link = Request(AccessLinkPurpose.PasswordReset);
        Doubles.Email.Failure = new EmailDeliveryException(EmailFailureCodes.Unavailable, isTransient: true);
        Enqueue(link);
        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.Retrying);
        var before = link.TokenHash;

        Doubles.Email.Failure = null;
        Enqueue(link);
        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.Sent);
        link.TokenHash.ShouldNotBe(before);
        link.TokenHash.ShouldBe(AccessTestDoubles.FakeTokens.Hash(Token(Doubles.Email.Sent.Single())));
    }

    [Fact]
    public async Task AReplacedClosedOrMissingRequest_SendsNothing()
    {
        var link = Request(AccessLinkPurpose.PasswordReset);
        Enqueue(link);
        link.Renew(AccessLinkPurpose.PasswordReset, AccessTestDoubles.Sha('s'), Doubles.Clock.UtcNow);
        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.Skipped);

        Enqueue(link);
        link.Close(Doubles.Clock.UtcNow);
        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.Skipped);

        Doubles.AccessLinks.Links.Clear();
        Enqueue(link);
        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.Skipped);
        Doubles.Email.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task WithoutTheApplicationAddress_TheDeliveryFails()
    {
        Doubles.Links = new ApplicationLinks(null);
        Enqueue(Request(AccessLinkPurpose.FirstAccess));
        (await ProcessAsync()).ShouldBe(EmailDeliveryOutcome.Failed);
        Doubles.EmailQueue.Completed.ShouldBe((EmailDeliveryStatus.Failed, EmailFailureCodes.Unexpected));
    }

    private AccessLink Request(AccessLinkPurpose purpose)
    {
        Doubles.Recipients.Add(user, "Ana");
        var link = AccessLink.Request(user, purpose, AccessTestDoubles.Sha('s'), Doubles.Clock.UtcNow);
        Doubles.AccessLinks.Add(link);
        return link;
    }

    private void Enqueue(AccessLink link) =>
        Doubles.EmailQueue.Enqueue(AccessLinkService.PasswordResetTemplate, user, nameof(AccessLink), link.RequestId, recipientType: "User");

    private Task<EmailDeliveryOutcome> ProcessAsync() =>
        Doubles.EmailDeliveries().ProcessNextAsync("worker", ProcurementTestDoubles.EmailPolicy, CancellationToken.None);

    private static string Token(EmailMessage message) => Regex.Match(message.TextBody, "#(token-[0-9a-f]{32})").Groups[1].Value;
}
