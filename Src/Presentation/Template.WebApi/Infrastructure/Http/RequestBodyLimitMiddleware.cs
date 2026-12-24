using Microsoft.AspNetCore.Http.Features;
using Template.Application.Common.Results;
using Template.Domain.Files;

namespace Template.WebApi.Infrastructure.Http;

/// <summary>
/// NFR-SEC-4 (Phase 33): request bodies are at most <see cref="MaxBodyBytes"/>. A declared <c>Content-Length</c> above
/// the limit is rejected before any body is read with <c>413</c> Problem Details (code <c>request.too-large</c>);
/// Kestrel's <c>MaxRequestBodySize</c> enforces the same limit for chunked bodies. Only the file upload accepts more:
/// one attachment (FIL-002) plus its multipart envelope, answered with <c>file.too-large</c>.
/// </summary>
public sealed class RequestBodyLimitMiddleware(RequestDelegate next, ApiResultMapper resultMapper)
{
    public const long MaxBodyBytes = 1024 * 1024;

    public const string ProblemCode = "request.too-large";

    public const string UploadPath = "/api/v2/files";

    public const long MaxUploadBytes = UploadPolicy.MaxBytes + 64 * 1024;

    public async Task InvokeAsync(HttpContext context)
    {
        var isUpload = HttpMethods.IsPost(context.Request.Method)
            && string.Equals(context.Request.Path.Value?.TrimEnd('/'), UploadPath, StringComparison.OrdinalIgnoreCase);
        if (isUpload && context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = MaxUploadBytes;
        if (context.Request.ContentLength > (isUpload ? MaxUploadBytes : MaxBodyBytes))
        {
            var problem = resultMapper.CreateStatusProblem(StatusCodes.Status413PayloadTooLarge, context);
            problem.Extensions["code"] = isUpload ? ProblemCodes.FileTooLarge : ProblemCode;
            await resultMapper.WriteAsync(context, problem);
            return;
        }

        await next(context);
    }
}
