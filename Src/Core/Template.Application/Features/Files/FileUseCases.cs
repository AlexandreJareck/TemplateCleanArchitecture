#nullable enable
using MediatR;
using Microsoft.Extensions.Logging;
using Template.Application.Common.Results;
using Template.Application.Features.Budgeting;
using Template.Application.Interfaces.Files;
using Template.Application.Logging;
using Template.Application.Services.Files;
using Template.Application.Services.Procurement;
using Template.Application.Wrappers;
using Template.Domain.Files;

namespace Template.Application.Features.Files;

/// <summary>Metadata of an uploaded file; <see cref="ExpiresAt"/> is when it is deleted unless a record references it first.</summary>
public sealed record StoredFileView(Guid Id, string FileName, string MediaType, long Length, string Sha256, DateTime CreatedAt, DateTime? ExpiresAt);

/// <summary>
/// FIL-002: stores the bytes of a future attachment. <see cref="OwnerType"/> is <c>purchase-requisition</c>,
/// <c>request-for-quotation</c> (a quote) or <c>purchase-order</c> (a receipt), and the actor must be allowed to write it.
/// </summary>
public sealed record UploadFileCommand(string? OwnerType, Guid OwnerId, string? FileName, string? MediaType, Stream Content, long Length)
    : IRequest<Result<StoredFileView>>;

/// <summary>FIL-003: the bytes of an attachment the actor may read through its owner.</summary>
public sealed record DownloadFileQuery(Guid Id) : IRequest<Result<FileDownload>>;

public sealed record FileDownload(Stream Content, string FileName, string MediaType, long Length);

public sealed class FileHandlers(
    IStoredFileRepository files,
    IFileStorage storage,
    IMalwareScanner scanner,
    FileOwnerAccess owners,
    ProcurementWriter writer,
    ILogger<FileHandlers> logger) :
    IRequestHandler<UploadFileCommand, Result<StoredFileView>>,
    IRequestHandler<DownloadFileQuery, Result<FileDownload>>
{
    public const string UploadedAction = "file.uploaded";
    public const string RejectedAction = "file.rejected";
    public const string DownloadedAction = "file.downloaded";

    /// <summary>
    /// The row is committed <c>Pending</c> before any byte is written and becomes <c>Available</c> only after the stored
    /// bytes were read back with the same digest (D30-4), so an interrupted upload is always found by FIL-005.
    /// </summary>
    public async Task<Result<StoredFileView>> Handle(UploadFileCommand request, CancellationToken cancellationToken)
    {
        if (writer.ActorId is not { } actor)
            return ProcurementWriter.Forbidden();
        if (await owners.CheckWriteAsync(request.OwnerType, request.OwnerId, cancellationToken) is { } denied)
            return denied;
        if (request.Length > UploadPolicy.MaxBytes)
            return FileErrors.TooLarge(UploadPolicy.MaxBytes).ToApplicationError();
        if (request.Length <= 0)
            return ApplicationError.Validation("file", "The file is empty.");

        var now = writer.UtcNow;
        var mediaType = request.MediaType?.Split(';')[0].Trim().ToLowerInvariant();
        var (file, error) = StoredFile.CreatePending(Guid.NewGuid(), request.OwnerType, request.OwnerId, request.FileName, mediaType,
            FileOwnerTypes.Classify(request.OwnerType!), actor, now, now + FileRetentionPolicy.V1.PendingUploadLifetime);
        if (error is not null)
            return error.ToApplicationError();
        if (!UploadPolicy.Allows(mediaType, file!.OriginalName) || !await FileContent.MatchesUploadAsync(request.Content, mediaType!, cancellationToken))
            return FileErrors.TypeNotAllowed.ToApplicationError();
        if (await files.CountUnattachedAsync(actor, now, cancellationToken) >= UploadPolicy.MaxUnattachedPerUser)
            return FileErrors.TooManyUnattached.ToApplicationError();

        files.Add(file);
        if (await CommitAsync(cancellationToken) is { } pending)
            return pending;
        try
        {
            var written = await storage.WriteAsync(file.Id, request.Content, mediaType!, UploadPolicy.MaxBytes, cancellationToken);
            if (await scanner.ScanAsync(file.Id, mediaType!, cancellationToken) == MalwareScanVerdict.Infected)
                return await DiscardAsync(file, "malware", audited: true, FileErrors.Infected.ToApplicationError(), cancellationToken);
            if (await FileContent.MeasureAsync(storage, file.Id, cancellationToken) != written)
                return Unavailable();
            if (file.MarkAvailable(written.Length, written.Sha256, UploadPolicy.MaxBytes, writer.UtcNow) is { } digest)
                return digest.ToApplicationError();
        }
        catch (MalwareScannerUnavailableException)
        {
            return await DiscardAsync(file, "not-scanned", audited: false, ScanUnavailable, cancellationToken);
        }
        catch (FileContentTooLargeException)
        {
            return FileErrors.TooLarge(UploadPolicy.MaxBytes).ToApplicationError();
        }
        catch (FileStorageUnavailableException)
        {
            logger.LogWarning(LogEvents.FileUploadFailed, "The upload {FileId} stays pending because the file storage is unavailable", file.Id);
            return Unavailable();
        }

        Audit(UploadedAction, file, ["FIL-002"]);
        return await CommitAsync(cancellationToken) is { } failure ? failure : new StoredFileView(
            file.Id, file.OriginalName, file.MediaType, file.Length!.Value, file.Sha256!, file.CreatedAtUtc, file.ExpiresAtUtc);
    }

    /// <summary>404 for a missing, loose or unreadable file, so an ID reveals nothing (FIL-003).</summary>
    public async Task<Result<FileDownload>> Handle(DownloadFileQuery request, CancellationToken cancellationToken)
    {
        var file = await files.FindAsync(request.Id, cancellationToken);
        if (file?.AttachedAtUtc is null || !file.IsDownloadable(writer.UtcNow)
            || !await owners.CanReadAsync(file.OwnerType, file.OwnerId, cancellationToken))
            return ProcurementWriter.NotFound("file");
        Stream? content;
        try
        {
            content = await storage.OpenReadAsync(file.Id, cancellationToken);
        }
        catch (FileStorageUnavailableException)
        {
            content = null;
        }

        if (content is null)
            return Unavailable();
        if (file.Classification == FileClassification.Confidential)
        {
            Audit(DownloadedAction, file, ["FIL-003"]);
            if (await CommitAsync(cancellationToken) is { } commit)
            {
                await content.DisposeAsync();
                return commit;
            }
        }

        return new FileDownload(content, file.OriginalName, file.MediaType, file.Length ?? 0);
    }

    /// <summary>
    /// Deletes a file that the scanner did not clear (FIL-006), so it neither stays in the storage nor counts for the
    /// limit of loose uploads. When the storage fails too, the row stays pending and FIL-005 deletes it.
    /// </summary>
    private async Task<ApplicationError> DiscardAsync(StoredFile file, string reason, bool audited, ApplicationError refusal, CancellationToken cancellationToken)
    {
        try
        {
            await storage.DeleteAsync(file.Id, cancellationToken);
            file.MarkDeleted(reason, writer.UtcNow);
        }
        catch (FileStorageUnavailableException)
        {
            logger.LogWarning(LogEvents.FileUploadFailed, "The refused upload {FileId} stays pending because the file storage is unavailable", file.Id);
        }

        if (audited)
            Audit(RejectedAction, file, ["FIL-006"]);
        return await CommitAsync(cancellationToken) ?? refusal;
    }

    private Task<ApplicationError?> CommitAsync(CancellationToken cancellationToken) =>
        writer.CommitAsync(_ => Task.FromResult<long?>(null), null, cancellationToken);

    private void Audit(string action, StoredFile file, string[] ruleIds) =>
        writer.Audit(action, AttachmentFiles.Resource, file.Id, ruleIds: ruleIds,
            details: new Dictionary<string, string>
            {
                ["ownerType"] = file.OwnerType,
                ["length"] = (file.Length ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture)
            });

    private static readonly ApplicationError ScanUnavailable =
        new(ProblemCodes.FileScanUnavailable, ErrorCategory.Unavailable, "The file could not be checked for malware; retry later.", "FIL-006");

    private static ApplicationError Unavailable() =>
        new(ProblemCodes.FileUnavailable, ErrorCategory.Unavailable, "The file storage is temporarily unavailable.", "FIL-003");
}
