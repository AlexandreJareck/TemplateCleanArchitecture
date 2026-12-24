using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shouldly;
using Template.Application.Security;

namespace Template.Functional.Tests.ApiEndpoints.v2;

/// <summary>
/// FIL-001..006 over HTTP: upload, attach by <c>fileId</c> and download for the three records that hold attachments
/// (requisition, quote and receipt), with the owner's read permission deciding who gets the bytes.
/// </summary>
public sealed class FilesFunctionalTests(ProcurementWebApplicationFactory factory) : IClassFixture<ProcurementWebApplicationFactory>
{
    private const string Files = "/api/v2/files";

    [Fact]
    public async Task RequisitionFile_UploadAttachDownloadRemove()
    {
        var scenario = await ProcurementScenario.CreateAsync(factory);
        var (draft, etag) = await scenario.DraftAsync();
        var id = draft.GetProperty("id").GetGuid();
        var fileId = await scenario.Requester.UploadedAsync("purchase-requisition", id, "proposta técnica.pdf");
        using (var loose = await scenario.Requester.GetAsync($"{Files}/{fileId}/content"))
            loose.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        using var attached = await scenario.Requester.PostAsync($"{ProcurementRoutes.Requisitions}/{id}/attachments", new { fileId }, etag);
        attached.StatusCode.ShouldBe(HttpStatusCode.OK, await attached.Content.ReadAsStringAsync());
        var attachment = (await ApiUser.ReadAsync(attached)).GetProperty("attachments")[0];
        attachment.GetProperty("fileName").GetString().ShouldBe("proposta técnica.pdf");
        attachment.GetProperty("status").GetString().ShouldBe("Available");
        attachment.GetProperty("fileId").GetGuid().ShouldBe(fileId);

        using (var download = await scenario.Requester.GetAsync($"{Files}/{fileId}/content"))
        {
            download.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await download.Content.ReadAsStringAsync()).ShouldBe("%PDF-1.7 synthetic attachment");
            download.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
            download.Content.Headers.ContentDisposition!.DispositionType.ShouldBe("attachment");
            download.Content.Headers.ContentDisposition.FileNameStar.ShouldBe("proposta técnica.pdf");
            download.Headers.CacheControl!.NoStore.ShouldBeTrue();
            download.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
        }

        var stranger = await ApiUser.CreateAsync(factory, SeededRoles.Requester);
        using (var foreign = await stranger.GetAsync($"{Files}/{fileId}/content"))
            foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using (var foreignUpload = await stranger.UploadAsync("purchase-requisition", id))
            foreignUpload.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using (var again = await scenario.Requester.PostAsync($"{ProcurementRoutes.Requisitions}/{id}/attachments", new { fileId }, attached.Headers.ETag!.Tag))
            again.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using var removed = await scenario.Requester.SendAsync(HttpMethod.Delete,
            $"{ProcurementRoutes.Requisitions}/{id}/attachments/{attachment.GetProperty("id").GetGuid()}", null, attached.Headers.ETag!.Tag);
        removed.StatusCode.ShouldBe(HttpStatusCode.OK, await removed.Content.ReadAsStringAsync());
        using var gone = await scenario.Requester.GetAsync($"{Files}/{fileId}/content");
        gone.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task QuoteFile_StaysWithTheRevisions_AndOnlyQuoteReadersDownloadIt()
    {
        var sourcing = await SourcingScenario.CreateAsync(factory);
        var requisition = await sourcing.SubmittedRequisitionAsync();
        var supplier = await sourcing.ActiveSupplierAsync();
        var (rfq, etag) = await sourcing.Buyer.CreateAsync(SourcingRoutes.Rfqs, new { requisitionId = requisition });
        var id = rfq.GetProperty("id").GetGuid();
        etag = await sourcing.InviteAsync(id, etag, supplier);
        using (var early = await sourcing.Buyer.UploadAsync("request-for-quotation", id))
            early.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        etag = await sourcing.PublishAsync(id, etag);
        using (var requester = await sourcing.Scenario.Requester.UploadAsync("request-for-quotation", id))
            requester.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var fileId = await sourcing.Buyer.UploadedAsync("request-for-quotation", id, "proposal.pdf");

        using var entered = await sourcing.Buyer.PostAsync($"{SourcingRoutes.Rfqs}/{id}/quotes", QuoteWith(supplier, "90.00", fileId), etag);
        entered.StatusCode.ShouldBe(HttpStatusCode.OK, await entered.Content.ReadAsStringAsync());
        var quoteId = (await ApiUser.ReadAsync(entered)).GetProperty("quotes")[0].GetProperty("id").GetGuid();
        using var revised = await sourcing.Buyer.PostAsync($"{SourcingRoutes.Rfqs}/{id}/quotes/{quoteId}/revisions", QuoteWith(supplier, "80.00", fileId), entered.Headers.ETag!.Tag);
        revised.StatusCode.ShouldBe(HttpStatusCode.OK, await revised.Content.ReadAsStringAsync());
        var revisions = (await ApiUser.ReadAsync(revised)).GetProperty("quotes")[0].GetProperty("revisions").EnumerateArray().ToArray();
        revisions.Length.ShouldBe(2);
        revisions.ShouldAllBe(revision => revision.GetProperty("attachments")[0].GetProperty("fileId").GetGuid() == fileId);
        using (var twice = await sourcing.Buyer.PostAsync($"{SourcingRoutes.Rfqs}/{id}/quotes/{quoteId}/revisions", QuoteWith(supplier, "70.00", fileId, fileId), revised.Headers.ETag!.Tag))
            twice.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using (var buyer = await sourcing.Buyer.GetAsync($"{Files}/{fileId}/content"))
            buyer.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var hidden = await sourcing.Scenario.Requester.GetAsync($"{Files}/{fileId}/content");
        hidden.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ReceiptFile_IsUploadedForTheOrder_AndMovesToThePostedReceipt()
    {
        var scenario = await PurchasingScenario.CreateApprovedAsync(factory);
        await scenario.DeliverAsync("procurement.approval.completed");
        var orderId = await scenario.SingleOrderIdAsync();
        var (_, draftTag) = await scenario.OrderAsync(scenario.Buyer, orderId);
        await scenario.IssueAsync(orderId, await scenario.UpdateDraftAsync(orderId, draftTag));
        var fileId = await scenario.Receiver.UploadedAsync("purchase-order", orderId, "delivery-note.pdf");

        using var posted = await scenario.Receiver.PostAsync("/api/v2/receipts", new
        {
            purchaseOrderId = orderId,
            receivedOn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"))),
            location = "Dock 2",
            deliveryReference = "NF-SYNTHETIC-2",
            lines = new[] { new { poLineNumber = 1, received = "3", accepted = "3", rejected = "0" } },
            attachments = new[] { new { fileId } }
        });
        posted.StatusCode.ShouldBe(HttpStatusCode.Created, await posted.Content.ReadAsStringAsync());
        var attachment = (await ApiUser.ReadAsync(posted)).GetProperty("receipt").GetProperty("attachments")[0];
        attachment.GetProperty("fileId").GetGuid().ShouldBe(fileId);
        attachment.GetProperty("fileName").GetString().ShouldBe("delivery-note.pdf");

        using (var receiver = await scenario.Receiver.GetAsync($"{Files}/{fileId}/content"))
            receiver.StatusCode.ShouldBe(HttpStatusCode.OK);
        var stranger = await ApiUser.CreateAsync(factory, SeededRoles.Requester);
        using var hidden = await stranger.GetAsync($"{Files}/{fileId}/content");
        hidden.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Upload_RefusesSizeTypeAndIncompleteForms_WithStableCodes()
    {
        var scenario = await ProcurementScenario.CreateAsync(factory);
        var id = (await scenario.DraftAsync()).Body.GetProperty("id").GetGuid();

        var largest = new byte[10 * 1024 * 1024];
        "%PDF-1.7"u8.CopyTo(largest);
        using (var accepted = await scenario.Requester.UploadAsync("purchase-requisition", id, largest))
            accepted.StatusCode.ShouldBe(HttpStatusCode.Created, await accepted.Content.ReadAsStringAsync());
        await ExpectAsync(scenario.Requester.UploadAsync("purchase-requisition", id, [.. largest, 0]), HttpStatusCode.RequestEntityTooLarge, "file.too-large");
        await ExpectAsync(scenario.Requester.UploadAsync("purchase-requisition", id, new byte[11 * 1024 * 1024]), HttpStatusCode.RequestEntityTooLarge, "file.too-large");
        await ExpectAsync(scenario.Requester.UploadAsync("purchase-requisition", id, "<html>"u8.ToArray()), HttpStatusCode.UnsupportedMediaType, "file.type-not-allowed");
        await ExpectAsync(scenario.Requester.UploadAsync("purchase-requisition", id, "<html>"u8.ToArray(), "page.html", "text/html"),
            HttpStatusCode.UnsupportedMediaType, "file.type-not-allowed");
        await ExpectAsync(scenario.Requester.UploadAsync("supplier", id), HttpStatusCode.BadRequest, "validation");
        await ExpectAsync(scenario.Requester.UploadAsync("purchase-requisition", id, []), HttpStatusCode.BadRequest, "validation");
        using var form = new MultipartFormDataContent { { new StringContent("purchase-requisition"), "ownerType" } };
        await ExpectAsync(scenario.Requester.SendFormAsync(Files, form), HttpStatusCode.BadRequest, "validation");

        var auditor = await ApiUser.CreateAsync(factory, SeededRoles.Auditor);
        await ExpectAsync(auditor.UploadAsync("purchase-requisition", id), HttpStatusCode.Forbidden, "auth.forbidden");
    }

    private static async Task ExpectAsync(Task<HttpResponseMessage> sending, HttpStatusCode status, string code)
    {
        using var response = await sending;
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync());
        (await ApiUser.CodeAsync(response)).ShouldBe(code);
    }

    private static JsonNode QuoteWith(Guid supplierId, string price, params Guid[] fileIds)
    {
        var body = JsonSerializer.SerializeToNode(SourcingScenario.QuoteBody(supplierId, price), JsonSerializerOptions.Web)!;
        body["lines"]![0]!["quantityOffered"] = 1.ToString(CultureInfo.InvariantCulture);
        body["attachments"] = new JsonArray(fileIds.Select(fileId => (JsonNode)new JsonObject { ["fileId"] = fileId }).ToArray());
        return body;
    }
}
