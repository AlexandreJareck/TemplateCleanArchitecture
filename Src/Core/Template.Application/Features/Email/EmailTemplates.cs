#nullable enable
using System.Globalization;
using System.Net;
using System.Text;
using Template.Application.Features.Purchasing;
using Template.Application.Messaging.Procurement;
using Template.Domain.Access;
using Template.Domain.Approvals;
using Template.Domain.Purchasing;
using Template.Domain.Reporting;
using Template.Domain.Sourcing;

namespace Template.Application.Features.Email;

public sealed record EmailContent(string Subject, string TextBody, string HtmlBody);

/// <summary>Who writes and who reads: organization name and time zone, contact, supplier and its country.</summary>
public sealed record EmailContext(string OrganizationName, string TimeZone, string ContactName, string SupplierName, string Country);

/// <summary>
/// Versioned messages. Suppliers read Portuguese in Brazil and English elsewhere, and never another supplier, an
/// estimate or an internal reason. Internal users read Portuguese, the default language of the web application. Every
/// value is HTML-encoded.
/// </summary>
public static class EmailTemplates
{
    private static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    /// <summary>Context of an internal reader; there is no supplier and the language is Portuguese.</summary>
    public static EmailContext Internal(string organizationName, string timeZone, string userName) =>
        new(organizationName, timeZone, userName, string.Empty, "BR");

    /// <summary>Messages about the end of an approval, read by the requester and the buyer.</summary>
    public static bool IsApprovalOutcome(string template) => OutcomeOf(template) is not null;

    /// <summary>State of the approval that an outcome message announces, or <c>null</c> for a message about an open step.</summary>
    public static ApprovalStatus? OutcomeOf(string template) => template switch
    {
        RfqNotificationPlanner.ApprovalApprovedTemplate => ApprovalStatus.Approved,
        RfqNotificationPlanner.ApprovalRejectedTemplate => ApprovalStatus.Rejected,
        RfqNotificationPlanner.ApprovalExpiredTemplate => ApprovalStatus.Expired,
        _ => null
    };

    public static EmailContent Approval(string template, ApprovalInstance approval, EmailContext context, string? link)
    {
        ArgumentNullException.ThrowIfNull(approval);
        ArgumentNullException.ThrowIfNull(context);
        var number = approval.RequisitionNumber;
        var (subject, intro) = template switch
        {
            RfqNotificationPlanner.ApprovalAssignedTemplate => ($"Aprovação pendente: {number}", "Uma compra espera a sua decisão."),
            RfqNotificationPlanner.ApprovalReminderTemplate => ($"Lembrete de aprovação: {number}", "Esta compra ainda espera a sua decisão, e o prazo está chegando."),
            RfqNotificationPlanner.ApprovalEscalatedTemplate => ($"Aprovação escalada: {number}",
                "O prazo do aprovador anterior terminou sem resposta. A decisão agora é sua ou do seu grupo."),
            RfqNotificationPlanner.ApprovalApprovedTemplate => ($"Compra aprovada: {number}", "A compra foi aprovada. O pedido segue para emissão."),
            RfqNotificationPlanner.ApprovalRejectedTemplate => ($"Compra recusada: {number}", "A compra foi recusada. O motivo está no sistema."),
            RfqNotificationPlanner.ApprovalExpiredTemplate => ($"Aprovação expirada: {number}", "O prazo de aprovação terminou sem uma decisão."),
            _ => throw new ArgumentOutOfRangeException(nameof(template), template, "The template is not an approval message.")
        };
        var details = new List<(string, string)>
        {
            ("Requisição", number),
            ("Valor", $"{approval.BaseCurrency} {approval.AmountEvaluated.ToString("N2", Portuguese)}")
        };
        if (!IsApprovalOutcome(template) && approval.CurrentStep is { DueAtUtc: { } due } step)
        {
            details.Add(("Nível", $"{step.Level} de {approval.FinalLevel}"));
            details.Add(("Decidir até", LocalTime(due, context, pt: true)));
        }

        return Compose(context, true, subject, intro, details, [], "Você recebe esta mensagem porque participa desta compra.",
            IsApprovalOutcome(template) ? "Ver detalhes" : "Abrir aprovação", link);
    }

    public static EmailContent Access(AccessLink accessLink, EmailContext context, string link)
    {
        ArgumentNullException.ThrowIfNull(accessLink);
        ArgumentNullException.ThrowIfNull(context);
        var first = accessLink.Purpose == AccessLinkPurpose.FirstAccess;
        return Compose(context, true,
            first ? "Crie a sua senha de acesso" : "Redefinição de senha",
            first ? $"Você tem acesso ao sistema de compras de {context.OrganizationName}. Crie a sua senha para entrar."
                : "Recebemos um pedido para trocar a sua senha. A senha atual continua valendo até você escolher outra.",
            [("Link válido até", LocalTime(accessLink.ExpiresAtUtc!.Value, context, pt: true)), ("Uso", "Uma única vez")], [],
            first ? "Se você não esperava esta mensagem, ignore-a e avise o administrador do sistema."
                : "Se não foi você que pediu, ignore esta mensagem: nada muda na sua conta.",
            first ? "Criar senha" : "Escolher nova senha", link);
    }

    public static EmailContent Report(ReportJob job, EmailContext context, string? link)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(context);
        var name = job.ReportType switch
        {
            ReportType.RequisitionPdf => "Requisição de compra (PDF)",
            ReportType.QuoteComparisonPdf => "Comparação de propostas (PDF)",
            ReportType.BudgetConsumptionXlsx => "Consumo do orçamento (Excel)",
            ReportType.SupplierQuotesXlsx => "Propostas por fornecedor (Excel)",
            _ => throw new ArgumentOutOfRangeException(nameof(job), job.ReportType, "The report is not announced to a user.")
        };
        var ready = job.Status == ReportJobStatus.Ready;
        var details = new List<(string, string)> { ("Relatório", name), ("Dados de", LocalTime(job.AsOfUtc, context, pt: true)) };
        if (ready && job.ExpiresAtUtc is { } expires)
            details.Add(("Disponível até", LocalTime(expires, context, pt: true)));
        return Compose(context, true, ready ? $"Relatório pronto: {name}" : $"Relatório não gerado: {name}",
            ready ? "O relatório que você pediu está pronto para baixar." : "Não foi possível gerar o relatório que você pediu. Você pode pedir de novo.",
            details, [], "Você recebe esta mensagem porque pediu este relatório.", "Abrir relatórios", link);
    }

    public static EmailContent Quotation(string template, RequestForQuotation rfq, EmailContext context)
    {
        ArgumentNullException.ThrowIfNull(rfq);
        ArgumentNullException.ThrowIfNull(context);
        var pt = IsPortuguese(context);
        var (subject, intro) = template switch
        {
            RfqNotificationPlanner.InvitationTemplate => pt
                ? ($"Convite para cotação {rfq.Number}", $"{context.OrganizationName} convida {context.SupplierName} a enviar uma cotação para os itens abaixo.")
                : ($"Invitation to quote {rfq.Number}", $"{context.OrganizationName} invites {context.SupplierName} to quote the items below."),
            RfqNotificationPlanner.DeadlineExtendedTemplate => pt
                ? ($"Novo prazo da cotação {rfq.Number}", "O prazo para enviar sua cotação foi prorrogado.")
                : ($"New deadline for quotation {rfq.Number}", "The deadline to send your quotation was extended."),
            RfqNotificationPlanner.ReminderTemplate => pt
                ? ($"Lembrete da cotação {rfq.Number}", "O prazo para enviar sua cotação está próximo. Se você já respondeu, desconsidere esta mensagem.")
                : ($"Reminder of quotation {rfq.Number}", "The deadline to send your quotation is close. If you have already answered, please ignore this message."),
            _ => throw new ArgumentOutOfRangeException(nameof(template), template, "The template is not a quotation message.")
        };
        var details = new List<(string, string)>
        {
            (pt ? "Cotação" : "Quotation", rfq.Number),
            (pt ? "Prazo para resposta" : "Answer by", LocalTime(rfq.DeadlineUtc!.Value, context, pt)),
            (pt ? "Necessário até" : "Needed by", Date(rfq.NeededBy, pt))
        };
        var items = rfq.Lines.OrderBy(line => line.LineNumber)
            .Select(line => new[]
            {
                line.LineNumber.ToString(CultureInfo.InvariantCulture), line.Description,
                $"{line.Quantity.ToString("#,##0.######", Culture(pt))} {line.UnitCode}"
            }).ToArray();
        return Compose(context, pt, subject, intro, details, items,
            pt
                ? "Responda a este e-mail com o preço de cada item, frete, descontos, impostos, condições de pagamento, prazo de entrega e validade da proposta."
                : "Please answer this e-mail with the price of each item, freight, discounts, taxes, payment terms, delivery time and validity of your quotation.");
    }

    public static EmailContent Order(PurchaseOrder order, EmailContext context)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(context);
        var pt = IsPortuguese(context);
        var details = new List<(string, string)>
        {
            (pt ? "Pedido" : "Purchase order", order.Number!),
            (pt ? "Cotação" : "Quotation", order.RfqNumber),
            (pt ? "Valor total" : "Total", $"{order.Currency} {order.Total.ToString("N2", Culture(pt))}"),
            (pt ? "Condições de pagamento" : "Payment terms", order.PaymentTerms)
        };
        if (!string.IsNullOrWhiteSpace(order.DeliveryAddress))
            details.Add((pt ? "Endereço de entrega" : "Delivery address", order.DeliveryAddress));
        return Compose(context, pt,
            pt ? $"Pedido de compra {order.Number}" : $"Purchase order {order.Number}",
            pt ? $"{context.OrganizationName} emitiu um pedido de compra para {context.SupplierName}. O documento completo está anexo em PDF."
                : $"{context.OrganizationName} issued a purchase order to {context.SupplierName}. The complete document is attached as a PDF.",
            details, [],
            pt ? "Responda a este e-mail para confirmar o recebimento do pedido." : "Please answer this e-mail to confirm that you received the order.");
    }

    private static EmailContent Compose(
        EmailContext context, bool pt, string subject, string intro, IReadOnlyList<(string Label, string Value)> details,
        IReadOnlyList<string[]> items, string closing, string? linkLabel = null, string? link = null)
    {
        var greeting = pt ? $"Olá, {context.ContactName}." : $"Hello, {context.ContactName}.";
        string[] headers = pt ? ["Item", "Descrição", "Quantidade"] : ["Item", "Description", "Quantity"];

        var text = new StringBuilder().AppendLine(greeting).AppendLine().AppendLine(intro).AppendLine();
        foreach (var (label, value) in details)
            text.AppendLine($"{label}: {value}");
        if (items.Count > 0)
        {
            text.AppendLine();
            foreach (var item in items)
                text.AppendLine($"{item[0]}. {item[1]} - {item[2]}");
        }

        if (link is not null)
            text.AppendLine().AppendLine($"{linkLabel}: {link}");
        text.AppendLine().AppendLine(closing).AppendLine().AppendLine(context.OrganizationName);

        const string cell = "padding:8px 12px 8px 0;border-bottom:1px solid #e6dfe8;text-align:left;vertical-align:top";
        var html = new StringBuilder()
            .Append($"<!DOCTYPE html><html lang=\"{(pt ? "pt-BR" : "en")}\"><head><meta charset=\"utf-8\"><title>{Encode(subject)}</title></head>")
            .Append("<body style=\"margin:0;padding:24px;background:#fbf3f9;color:#15121d;font-family:Arial,Helvetica,sans-serif;font-size:16px;line-height:1.5\">")
            .Append("<div style=\"max-width:640px;margin:0 auto;background:#ffffff;border:1px solid #e6dfe8;border-radius:16px;overflow:hidden\">")
            .Append($"<div style=\"background:#ff7dbb;padding:16px 24px;font-weight:bold\">{Encode(context.OrganizationName)}</div><div style=\"padding:24px\">")
            .Append($"<h1 style=\"margin:0 0 16px;font-size:22px\">{Encode(subject)}</h1><p>{Encode(greeting)}</p><p>{Encode(intro)}</p>")
            .Append("<table role=\"presentation\" style=\"border-collapse:collapse;width:100%\">");
        foreach (var (label, value) in details)
            html.Append($"<tr><td style=\"{cell};width:40%\">{Encode(label)}</td><td style=\"{cell}\"><strong>{Encode(value)}</strong></td></tr>");
        html.Append("</table>");
        if (items.Count > 0)
        {
            html.Append("<table style=\"border-collapse:collapse;width:100%;margin-top:24px\"><tr>");
            foreach (var header in headers)
                html.Append($"<th style=\"{cell}\">{Encode(header)}</th>");
            html.Append("</tr>");
            foreach (var item in items)
                html.Append("<tr>").AppendJoin(string.Empty, item.Select(value => $"<td style=\"{cell}\">{Encode(value)}</td>")).Append("</tr>");
            html.Append("</table>");
        }

        if (link is not null)
            html.Append("<p style=\"margin:24px 0 0\"><a style=\"display:inline-block;padding:12px 20px;border-radius:12px;background:#ff7dbb;color:#15121d;font-weight:bold;text-decoration:none\" ")
                .Append($"href=\"{Encode(link)}\">{Encode(linkLabel!)}</a></p>");
        html.Append($"<p style=\"margin:24px 0 0\">{Encode(closing)}</p></div></div></body></html>");
        return new EmailContent(subject, text.ToString(), html.ToString());
    }

    private static bool IsPortuguese(EmailContext context) => string.Equals(context.Country, "BR", StringComparison.OrdinalIgnoreCase);

    private static CultureInfo Culture(bool pt) => pt ? Portuguese : English;

    private static string Date(DateOnly date, bool pt) => date.ToString(pt ? "dd/MM/yyyy" : "d MMMM yyyy", Culture(pt));

    /// <summary>Deadline on the organization calendar with its UTC offset, because the supplier may be elsewhere.</summary>
    private static string LocalTime(DateTime utc, EmailContext context, bool pt)
    {
        var local = TimeZoneInfo.ConvertTime(new DateTimeOffset(utc, TimeSpan.Zero), TimeZoneInfo.FindSystemTimeZoneById(context.TimeZone));
        return local.ToString(pt ? "dd/MM/yyyy HH:mm" : "d MMMM yyyy HH:mm", Culture(pt)) + $" (UTC{local.ToString("zzz", CultureInfo.InvariantCulture)})";
    }

    private static string Encode(string value) => WebUtility.HtmlEncode(value);
}
