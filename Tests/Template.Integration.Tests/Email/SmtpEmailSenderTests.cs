using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using MimeKit;
using Shouldly;
using Template.Application.Interfaces.Email;
using Template.Infrastructure.Email;

namespace Template.Integration.Tests.Email;

/// <summary>SMTP adapter against a loopback server; no external mail server is contacted. Synthetic data only.</summary>
public sealed class SmtpEmailSenderTests : IAsyncLifetime
{
    private readonly FakeSmtpServer server = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await server.DisposeAsync();

    [Fact]
    public async Task AMessage_ArrivesWithBothBodies_TheAttachment_AndAnIdentityThatDoesNotChange()
    {
        var sender = Sender(settings =>
        {
            settings["ReplyToAddress"] = "compras@example.test";
            settings["IdempotencyHeaderName"] = "Resend-Idempotency-Key";
        });
        var message = Message() with { Attachments = [new EmailAttachment("PO-2026-000001.pdf", "application/pdf", "%PDF-1.7 synthetic"u8.ToArray())] };

        sender.IsEnabled.ShouldBeTrue();
        await sender.SendAsync(message, default);
        await sender.SendAsync(message, default);

        var received = server.Messages.Select(Parse).ToArray();
        received.Length.ShouldBe(2);
        received.Select(mime => mime.MessageId).Distinct().ShouldBe([$"{message.DeliveryId:N}@example.test"]);
        var mail = received[0];
        mail.Subject.ShouldBe("Convite para cotação");
        mail.From.Mailboxes.Single().Address.ShouldBe("sistema@example.test");
        mail.ReplyTo.Mailboxes.Single().Address.ShouldBe("compras@example.test");
        (mail.To.Mailboxes.Single().Name, mail.To.Mailboxes.Single().Address).ShouldBe(("José Sintético", "contact@example.invalid"));
        mail.TextBody!.Trim().ShouldBe("Olá, José.");
        mail.HtmlBody!.ShouldContain("<p>Olá</p>");
        mail.Headers["Resend-Idempotency-Key"].ShouldBe(message.DeliveryId.ToString("N"));
        mail.Headers["Auto-Submitted"].ShouldBe("auto-generated");
        var attachment = mail.Attachments.OfType<MimePart>().ShouldHaveSingleItem();
        attachment.FileName.ShouldBe("PO-2026-000001.pdf");
        using var content = new MemoryStream();
        await attachment.Content!.DecodeToAsync(content);
        content.ToArray().ShouldBe("%PDF-1.7 synthetic"u8.ToArray());
    }

    [Theory]
    [InlineData("RCPT", "550 mailbox does not exist", EmailFailureCodes.Rejected, false)]
    [InlineData(".", "554 refused content", EmailFailureCodes.Rejected, false)]
    [InlineData("RCPT", "451 greylisted, try again", EmailFailureCodes.Unavailable, true)]
    [InlineData(".", "452 daily quota exceeded", EmailFailureCodes.Unavailable, true)]
    [InlineData("MAIL", "", EmailFailureCodes.Unavailable, true)]
    public async Task ARefusal_BecomesAStableCode_WithoutTheServerReply(string command, string reply, string code, bool transient)
    {
        server.Replies[command] = reply;
        var failure = await Should.ThrowAsync<EmailDeliveryException>(() => Sender().SendAsync(Message(), default));
        (failure.FailureCode, failure.IsTransient).ShouldBe((code, transient));
        failure.Message.ShouldNotContain("example");
        if (reply.Length > 0)
            failure.Message.ShouldNotContain(reply);
    }

    [Fact]
    public async Task AnAcceptedMessage_IsNotRepeated_WhenTheGoodbyeFails()
    {
        server.Replies["QUIT"] = "";
        await Sender().SendAsync(Message(), default);
        server.Messages.Count.ShouldBe(1);
    }

    [Fact]
    public async Task AServerWithoutTls_NeverReceivesTheMessageOrTheCredentials()
    {
        var sender = Sender(settings =>
        {
            settings["Security"] = "StartTls";
            settings["UserName"] = "synthetic-user";
            settings["Password"] = Guid.NewGuid().ToString("N");
        });
        var failure = await Should.ThrowAsync<EmailDeliveryException>(() => sender.SendAsync(Message(), default));
        (failure.FailureCode, failure.IsTransient).ShouldBe((EmailFailureCodes.NotAuthorized, true));
        server.Messages.ShouldBeEmpty();
        server.Commands.ShouldAllBe(command => !command.StartsWith("AUTH", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AnUnreachableOrSilentServer_IsTransient_AndCancellationIsNotAFailure()
    {
        int closedPort;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            closedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        (await Should.ThrowAsync<EmailDeliveryException>(() =>
            Sender(settings => settings["Port"] = closedPort.ToString(System.Globalization.CultureInfo.InvariantCulture)).SendAsync(Message(), default)))
            .IsTransient.ShouldBeTrue();

        server.GreetingDelay = TimeSpan.FromSeconds(2);
        (await Should.ThrowAsync<EmailDeliveryException>(() => Sender(settings => settings["Timeout"] = "00:00:00.200").SendAsync(Message(), default)))
            .FailureCode.ShouldBe(EmailFailureCodes.Unavailable);
        using var cancelled = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Should.ThrowAsync<OperationCanceledException>(() => Sender().SendAsync(Message(), cancelled.Token));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not an address")]
    [InlineData("a@example.invalid, b@example.invalid")]
    [InlineData("a@example.invalid\r\nBcc: b@example.invalid")]
    public async Task AnInvalidAddress_IsRefusedBeforeConnecting(string address)
    {
        var failure = await Should.ThrowAsync<EmailDeliveryException>(() => Sender().SendAsync(Message() with { RecipientAddress = address }, default));
        (failure.FailureCode, failure.IsTransient).ShouldBe((EmailFailureCodes.MissingAddress, false));
        server.Commands.ShouldBeEmpty();
    }

    [Fact]
    public async Task ADisabledChannel_SendsNothing_AndNeedsNoOtherSetting()
    {
        var sender = Sender(settings => { settings["Enabled"] = "false"; settings["Host"] = ""; });
        sender.IsEnabled.ShouldBeFalse();
        (await Should.ThrowAsync<EmailDeliveryException>(() => sender.SendAsync(Message(), default))).FailureCode.ShouldBe(EmailFailureCodes.Disabled);
    }

    [Theory]
    [InlineData("Host", "")]
    [InlineData("Port", "0")]
    [InlineData("Security", "9")]
    [InlineData("FromAddress", "nobody")]
    [InlineData("ReplyToAddress", "nobody")]
    [InlineData("UserName", "only-the-user")]
    [InlineData("IdempotencyHeaderName", "Bad Header:")]
    [InlineData("Timeout", "00:03:00")]
    [InlineData("ApplicationUrl", "app.example.test")]
    [InlineData("ApplicationUrl", "ftp://app.example.test")]
    [InlineData("ApplicationUrl", "https://user:pass@app.example.test")]
    [InlineData("ApplicationUrl", "https://app.example.test/?a=b")]
    public void AnInvalidSetting_IsNamedAtStartup(string key, string value) =>
        Should.Throw<OptionsValidationException>(() => Sender(settings => settings[key] = value).IsEnabled).Message.ShouldContain($"EmailSettings:{key}");

    [Theory]
    [InlineData("https://app.example.test", "https://app.example.test/approvals/1")]
    [InlineData("https://app.example.test/hub/", "https://app.example.test/hub/approvals/1")]
    [InlineData("", null)]
    public void Links_StartAtTheApplicationAddress(string address, string? expected) =>
        Provider(settings => settings["ApplicationUrl"] = address).GetRequiredService<ApplicationLinks>().To("approvals/1").ShouldBe(expected);

    [Fact]
    public void Credentials_AreNeverAcceptedWithoutTls()
    {
        var password = Guid.NewGuid().ToString("N");
        var failure = Should.Throw<OptionsValidationException>(() => Sender(settings =>
        {
            settings["UserName"] = "synthetic-user";
            settings["Password"] = password;
        }).IsEnabled);
        failure.Message.ShouldContain("EmailSettings:Security");
        failure.Message.ShouldNotContain(password);
    }

    private static MimeMessage Parse(string raw) => MimeMessage.Load(new MemoryStream(Encoding.UTF8.GetBytes(raw)));

    private static EmailMessage Message() => new(
        Guid.NewGuid(), "José Sintético", "contact@example.invalid", "Convite para cotação", "Olá, José.", "<html><body><p>Olá</p></body></html>", []);

    private IEmailSender Sender(Action<Dictionary<string, string?>>? change = null) => Provider(change).GetRequiredService<IEmailSender>();

    private ServiceProvider Provider(Action<Dictionary<string, string?>>? change)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Enabled"] = "true",
            ["Host"] = "127.0.0.1",
            ["Port"] = server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Security"] = "None",
            ["FromAddress"] = "sistema@example.test"
        };
        change?.Invoke(settings);
        var services = new ServiceCollection();
        services.TryAddSingleton<IEmailSender, DisabledEmailSender>();
        services.AddEmailInfrastructure(new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(pair => $"EmailSettings:{pair.Key}", pair => pair.Value)).Build());
        return services.BuildServiceProvider();
    }
}
