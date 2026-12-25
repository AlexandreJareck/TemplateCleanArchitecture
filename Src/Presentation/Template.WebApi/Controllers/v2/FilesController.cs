using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Template.Application.Common.Results;
using Template.Application.Features.Files;
using Template.Application.Security;
using Template.WebApi.Infrastructure.Http;
using Template.WebApi.Infrastructure.Security;

namespace Template.WebApi.Controllers.v2;

/// <summary>
/// Attachment files (FIL-001..006). A file is uploaded for a record first and attached by its ID when the requisition
/// attachment, quote or receipt is written; a file nobody attaches is deleted after 24 hours. Storage URLs never leave
/// the API.
/// </summary>
[ApiVersion("2.0")]
[Route("api/v{version:apiVersion}/files")]
[StableProblemCodes]
[NoStoreSecurityHeaders]
public sealed class FilesController(ISender sender, ApiResultMapper resultMapper) : MasterDataControllerBase(sender, resultMapper)
{
    /// <summary>
    /// Upload one file of at most 10 MB (PDF, PNG, JPEG, TXT, CSV, XLSX or DOCX; the content and the extension must match
    /// the declared type). Requires <c>files.upload</c> and permission to change the record. Repeating a request stores
    /// another file, which expires unless it is attached, so no <c>Idempotency-Key</c> is needed.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="ownerType"><c>purchase-requisition</c>, <c>request-for-quotation</c> (for a quote) or <c>purchase-order</c> (for a receipt).</param>
    /// <param name="ownerId">ID of that record.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpPost]
    [HasPermission(Permissions.FilesUpload)]
    [Consumes("multipart/form-data")]
    [Produces("application/json")]
    [ProblemCodes(ProblemCodes.Validation, ProblemCodes.NotFound, ProblemCodes.InvalidTransition, ProblemCodes.FileTooLarge, ProblemCodes.FileTypeNotAllowed,
        ProblemCodes.FileInfected, ProblemCodes.FileScanUnavailable, ProblemCodes.FileLimitReached, ProblemCodes.FileUnavailable, ProblemCodes.SessionExpired, ProblemCodes.Forbidden)]
    [ProducesResponseType(typeof(StoredFileView), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status413PayloadTooLarge, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> Upload(
        [BindRequired] IFormFile file, [FromForm, BindRequired] string ownerType, [FromForm, BindRequired] Guid ownerId, CancellationToken cancellationToken)
    {
        await using var content = file.OpenReadStream();
        return await SendAsync(new UploadFileCommand(ownerType, ownerId, file.FileName, file.ContentType, content, file.Length),
            stored => Created($"/api/v2/files/{stored.Id}/content", stored), cancellationToken);
    }

    /// <summary>
    /// Download an attached file (FIL-003). Whoever may read the requisition, the quotes or the receipt may read its
    /// files; any other ID answers 404. 503 when the storage is unavailable.
    /// </summary>
    [HttpGet("{id:guid}/content")]
    [Authorize]
    [ProblemCodes(ProblemCodes.NotFound, ProblemCodes.FileUnavailable, ProblemCodes.SessionExpired)]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK, "application/octet-stream")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public Task<IActionResult> Download(Guid id, CancellationToken cancellationToken) =>
        SendAsync(new DownloadFileQuery(id), file => new AttachmentStreamResult(file.Content, file.MediaType, file.FileName, file.Length), cancellationToken);
}
