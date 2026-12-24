using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using Template.Application.Interfaces.Email;

namespace Template.Infrastructure.Email;

/// <summary>
/// SMTP adapter on MailKit: one connection per message, certificate validation always on, and every failure reported as
/// a stable code without the address or the server reply. The message ID comes from the delivery, so repeated attempts
/// carry the same identity.
/// </summary>
public sealed class SmtpEmailSender(IOptions<EmailSettings> options, TimeProvider timeProvider) : IEmailSender
{
    public bool IsEnabled => options.Value.Enabled;

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var settings = options.Value;
        if (!settings.Enabled)
            throw new EmailDeliveryException(EmailFailureCodes.Disabled, isTransient: true);
        using var mime = Build(message, settings);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.Timeout);
        using var client = new SmtpClient();
        try
        {
            await client.ConnectAsync(settings.Host, settings.Port, settings.Security switch
            {
                EmailSecurity.Tls => SecureSocketOptions.SslOnConnect,
                EmailSecurity.StartTls => SecureSocketOptions.StartTls,
                _ => SecureSocketOptions.None
            }, timeout.Token);
            if (settings.UserName.Length > 0)
                await client.AuthenticateAsync(settings.UserName, settings.Password, timeout.Token);
            await client.SendAsync(mime, timeout.Token);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && Classify(exception) is { } failure)
        {
            throw new EmailDeliveryException(failure.Code, failure.IsTransient, exception);
        }

        // The server already accepted the message: a failed goodbye must not cause a second send.
        try
        {
            await client.DisconnectAsync(quit: true, timeout.Token);
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ProtocolException or CommandException)
        {
        }
    }

    internal MimeMessage Build(EmailMessage message, EmailSettings settings)
    {
        if (!EmailSettingsValidator.IsAddress(message.RecipientAddress))
            throw new EmailDeliveryException(EmailFailureCodes.MissingAddress, isTransient: false);
        var mime = new MimeMessage
        {
            Subject = message.Subject,
            Date = timeProvider.GetUtcNow(),
            MessageId = $"{message.DeliveryId:N}@{settings.FromAddress[(settings.FromAddress.LastIndexOf('@') + 1)..]}"
        };
        mime.From.Add(new MailboxAddress(settings.FromName, settings.FromAddress));
        mime.To.Add(new MailboxAddress(message.RecipientName, message.RecipientAddress));
        if (settings.ReplyToAddress.Length > 0)
            mime.ReplyTo.Add(new MailboxAddress(settings.FromName, settings.ReplyToAddress));
        if (settings.IdempotencyHeaderName.Length > 0)
            mime.Headers.Add(settings.IdempotencyHeaderName, message.DeliveryId.ToString("N"));
        // Automatic notification (RFC 3834): out-of-office responders stay silent.
        mime.Headers.Add("Auto-Submitted", "auto-generated");

        var body = new BodyBuilder { TextBody = message.TextBody, HtmlBody = message.HtmlBody };
        foreach (var attachment in message.Attachments)
            body.Attachments.Add(attachment.FileName, attachment.Content.ToArray(), ContentType.Parse(attachment.MediaType));
        mime.Body = body.ToMessageBody();
        return mime;
    }

    internal static (string Code, bool IsTransient)? Classify(Exception exception) => exception switch
    {
        // 5xx is final for this message; 4xx (throttling, greylisting, quota) asks for a later attempt.
        SmtpCommandException command when (int)command.StatusCode >= 500 => (EmailFailureCodes.Rejected, false),
        // A wrong credential or certificate is corrected by an operator, so the delivery keeps its remaining attempts.
        AuthenticationException or SslHandshakeException or ServiceNotAuthenticatedException => (EmailFailureCodes.NotAuthorized, true),
        // The server offers no STARTTLS: refuse to continue in plain text.
        NotSupportedException => (EmailFailureCodes.NotAuthorized, true),
        SmtpCommandException or ProtocolException or IOException or SocketException or OperationCanceledException or TimeoutException =>
            (EmailFailureCodes.Unavailable, true),
        _ => null
    };
}
