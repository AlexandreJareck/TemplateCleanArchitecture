using Microsoft.Extensions.Options;
using Template.Application.Interfaces.Email;
using MimeKit;

namespace Template.Infrastructure.Email;

public enum EmailSecurity
{
    /// <summary>TLS from the first byte (usually port 465).</summary>
    Tls,

    /// <summary>Mandatory upgrade to TLS (usually port 587); never falls back to plain text.</summary>
    StartTls,

    /// <summary>Plain text, only for a local capture server and never with credentials.</summary>
    None
}

/// <summary>
/// Outbound SMTP settings (section <c>EmailSettings</c>). Any provider with SMTP works by configuration alone.
/// <see cref="Password"/> is a secret with no committed value and is never logged.
/// </summary>
public sealed class EmailSettings
{
    public const string SectionName = "EmailSettings";

    public bool Enabled { get; set; }
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public EmailSecurity Security { get; set; } = EmailSecurity.StartTls;
    public string UserName { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string FromAddress { get; set; } = string.Empty;
    public string FromName { get; set; } = "Procurement Hub";

    /// <summary>Mailbox that receives the supplier answers; empty means <see cref="FromAddress"/>.</summary>
    public string ReplyToAddress { get; set; } = string.Empty;

    /// <summary>Optional provider header that carries the delivery ID and drops repeated sends (Resend: <c>Resend-Idempotency-Key</c>).</summary>
    public string IdempotencyHeaderName { get; set; } = string.Empty;

    /// <summary>Public address of the web application, for the links of internal messages; empty sends them without a link.</summary>
    public string ApplicationUrl { get; set; } = string.Empty;

    /// <summary>Limit of one complete send: connection, authentication and transfer.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>Startup validation; failure messages name keys only.</summary>
public sealed class EmailSettingsValidator : IValidateOptions<EmailSettings>
{
    public ValidateOptionsResult Validate(string? name, EmailSettings options)
    {
        if (!options.Enabled)
            return ValidateOptionsResult.Success;
        var failures = new List<string>();
        void Require(bool valid, string message)
        {
            if (!valid)
                failures.Add($"{EmailSettings.SectionName}:{message}");
        }

        Require(Uri.CheckHostName(options.Host) != UriHostNameType.Unknown, "Host must be a host name or an IP address.");
        Require(options.Port is >= 1 and <= 65535, "Port must be between 1 and 65535.");
        Require(Enum.IsDefined(options.Security), "Security must be Tls, StartTls or None.");
        Require(IsAddress(options.FromAddress), "FromAddress must be an e-mail address.");
        Require(options.ReplyToAddress.Length == 0 || IsAddress(options.ReplyToAddress), "ReplyToAddress must be empty or an e-mail address.");
        Require(options.UserName.Length == 0 == (options.Password.Length == 0), "UserName and Password must be configured together.");
        Require(options.Security != EmailSecurity.None || options.UserName.Length == 0, "Security None does not accept credentials.");
        Require(options.IdempotencyHeaderName.All(character => char.IsAsciiLetterOrDigit(character) || character == '-'),
            "IdempotencyHeaderName must be a header name.");
        Require(options.ApplicationUrl.Length == 0 || LinksTo(options.ApplicationUrl).BaseUrl is not null,
            "ApplicationUrl must be empty or an absolute http or https address without credentials or query.");
        Require(options.Timeout > TimeSpan.Zero && options.Timeout <= TimeSpan.FromMinutes(2), "Timeout must be between 0 and 2 minutes.");
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    /// <summary>Links below the address, whether or not it ends with a slash; none when the address is not usable.</summary>
    internal static ApplicationLinks LinksTo(string value) =>
        new(Uri.TryCreate(value.TrimEnd('/') + "/", UriKind.Absolute, out var url) && url.Scheme is "http" or "https"
            && url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 ? url : null);

    internal static bool IsAddress(string value) =>
        MailboxAddress.TryParse(value, out var mailbox) && mailbox.Address == value && value.Contains('@', StringComparison.Ordinal);
}
