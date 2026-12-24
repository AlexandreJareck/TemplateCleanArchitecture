#nullable enable
using Template.Application.Common.Results;
using Template.Application.Features.Budgeting;
using Template.Application.Features.Purchasing;
using Template.Application.Features.Requisitions;
using Template.Application.Features.Sourcing;
using Template.Application.Interfaces.Files;
using Template.Application.Interfaces.Purchasing;
using Template.Application.Interfaces.Requisitions;
using Template.Application.Interfaces.Sourcing;
using Template.Application.Security;
using Template.Application.Services.Procurement;
using Template.Application.Wrappers;
using Template.Domain.Common;
using Template.Domain.Files;
using Template.Domain.Sourcing;

namespace Template.Application.Features.Files;

/// <summary>
/// Records that hold attachments. A receipt does not exist before it is posted, so its files are uploaded for the
/// purchase order and move to the receipt when it is posted.
/// </summary>
public static class FileOwnerTypes
{
    public const string Requisition = RequisitionAudit.Resource;
    public const string Rfq = SourcingAudit.Resource;
    public const string PurchaseOrder = PurchasingAudit.Resource;
    public const string Receipt = PurchasingAudit.ReceiptResource;

    /// <summary>Quote files carry prices, so their downloads are audited (FIL-003, SRC-021).</summary>
    public static FileClassification Classify(string ownerType) =>
        ownerType == Rfq ? FileClassification.Confidential : FileClassification.Internal;
}

/// <summary>Owner side of FIL-002/FIL-003: who may add a file to a record and who may read its files.</summary>
public sealed class FileOwnerAccess(
    IPurchaseRequisitionRepository requisitions,
    IRequestForQuotationRepository rfqs,
    IPurchaseOrderRepository orders,
    RequisitionAccess requisitionAccess,
    SourcingAccess sourcingAccess,
    PurchasingAccess purchasingAccess,
    ProcurementWriter writer)
{
    /// <summary><c>null</c> when the actor may add a file to the record in its current state.</summary>
    public async Task<ApplicationError?> CheckWriteAsync(string? ownerType, Guid ownerId, CancellationToken cancellationToken)
    {
        switch (ownerType)
        {
            case FileOwnerTypes.Requisition:
                var requisition = await requisitions.FindAsync(ownerId, cancellationToken);
                if (requisition is null || !await requisitionAccess.CanReadAsync(requisition, cancellationToken))
                    return RequisitionAudit.NotFound();
                if (!await requisitionAccess.CanEditAsync(requisition, cancellationToken))
                    return ProcurementWriter.Forbidden();
                return requisition.IsTerminal ? Closed(requisition.Status.ToString()) : null;
            case FileOwnerTypes.Rfq:
                if (!await sourcingAccess.MayReadAsync(cancellationToken) || await rfqs.FindAsync(ownerId, cancellationToken) is not { } rfq)
                    return SourcingAudit.NotFound();
                if (!await writer.HasPermissionAsync(Permissions.SourcingQuotesEnter, cancellationToken))
                    return ProcurementWriter.Forbidden();
                return rfq.Status == RfqStatus.Published ? null : Closed(rfq.Status.ToString());
            case FileOwnerTypes.PurchaseOrder:
                var order = await orders.FindAsync(ownerId, cancellationToken);
                if (order is null || !(await purchasingAccess.VisibilityAsync(cancellationToken)).CanRead(order))
                    return PurchasingAudit.NotFound();
                if (!await writer.HasPermissionAsync(Permissions.ReceivingReceiptsCreate, cancellationToken))
                    return ProcurementWriter.Forbidden();
                return order.IsReceivable ? null : Closed(order.Status.ToString());
            default:
                return ApplicationError.Validation("ownerType",
                    $"The owner type must be {FileOwnerTypes.Requisition}, {FileOwnerTypes.Rfq} or {FileOwnerTypes.PurchaseOrder}.");
        }
    }

    public async Task<bool> CanReadAsync(string ownerType, Guid ownerId, CancellationToken cancellationToken) => ownerType switch
    {
        FileOwnerTypes.Requisition => await requisitions.FindAsync(ownerId, cancellationToken) is { } requisition
            && await requisitionAccess.CanReadAsync(requisition, cancellationToken),
        FileOwnerTypes.Rfq => await sourcingAccess.CommercialVisibleAsync(cancellationToken),
        FileOwnerTypes.Receipt => await purchasingAccess.MayReadReceiptsAsync(cancellationToken),
        _ => false
    };

    private static ApplicationError Closed(string status) =>
        DomainError.InvalidTransition(status, "The record accepts no file in its current state.", "FIL-004").ToApplicationError();
}

/// <summary>
/// Binds uploads to the record that is being written, in the same commit (FIL-002/004). The stored metadata is
/// authoritative: a client cannot rename a file or change its type while attaching it.
/// </summary>
public sealed class AttachmentFiles(IStoredFileRepository files, ProcurementWriter writer)
{
    public const string Resource = "stored-file";
    public const string AttachedAction = "file.attached";

    /// <summary>The actor's own live upload for the record, or a validation error on <c>fileId</c>.</summary>
    public async Task<(StoredFile? File, ApplicationError? Error)> FindUploadAsync(
        Guid fileId, string ownerType, Guid ownerId, CancellationToken cancellationToken)
    {
        var file = await files.FindAsync(fileId, cancellationToken);
        return file is not null && file.CreatedBy is { } creator && creator == writer.ActorId && file.OwnerType == ownerType && file.OwnerId == ownerId
            && file.AttachedAtUtc is null && file.IsDownloadable(writer.UtcNow)
            ? (file, null)
            : (null, FileErrors.NotAttachable.ToApplicationError());
    }

    /// <summary>
    /// Resolves the files of a new quote revision or receipt. <paramref name="reusable"/> holds files the same record
    /// already owns, so a revised quote can keep the files of its previous revision.
    /// </summary>
    public async Task<(IReadOnlyDictionary<Guid, StoredFile> Files, ApplicationError? Error)> FindAllAsync(
        IEnumerable<Guid?> fileIds, string ownerType, Guid ownerId, IReadOnlySet<Guid> reusable, CancellationToken cancellationToken)
    {
        var found = new Dictionary<Guid, StoredFile>();
        foreach (var id in fileIds.OfType<Guid>())
        {
            var (file, error) = reusable.Contains(id) && await files.FindAsync(id, cancellationToken) is { } kept
                ? (kept, null)
                : await FindUploadAsync(id, ownerType, ownerId, cancellationToken);
            if (error is null && !found.TryAdd(id, file!))
                error = ApplicationError.Validation("fileId", "A file is attached at most once.");
            if (error is not null)
                return (found, error);
        }

        return (found, null);
    }

    public void AttachAll(IEnumerable<StoredFile> uploads, string ownerType, Guid ownerId)
    {
        foreach (var file in uploads.Where(file => file.AttachedAtUtc is null))
        {
            if (file.Attach(ownerType, ownerId, writer.UtcNow) is not null)
                throw new InvalidOperationException("A checked upload could not be attached.");
            writer.Audit(AttachedAction, Resource, file.Id, ruleIds: ["FIL-002", "FIL-004"],
                details: new Dictionary<string, string> { ["ownerType"] = ownerType });
        }
    }

    /// <summary>The bytes of removed draft attachments expire at once and the retention pass deletes them (FIL-005).</summary>
    public async Task DetachAsync(IEnumerable<Guid?> fileIds, CancellationToken cancellationToken)
    {
        foreach (var id in fileIds.OfType<Guid>())
            (await files.FindAsync(id, cancellationToken))?.Detach(writer.UtcNow);
    }
}
