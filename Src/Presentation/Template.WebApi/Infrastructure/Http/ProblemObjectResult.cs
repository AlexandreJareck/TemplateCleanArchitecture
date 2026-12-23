using Microsoft.AspNetCore.Mvc;

namespace Template.WebApi.Infrastructure.Http;

/// <summary>
/// Problem Details with the <c>application/problem+json</c> media type (RFC 9457). <c>[Produces]</c> on a controller
/// replaces the content types of every <see cref="ObjectResult"/>, so the type is set again right before writing.
/// </summary>
public sealed class ProblemObjectResult : ObjectResult
{
    public const string MediaType = "application/problem+json";

    public ProblemObjectResult(ProblemDetails problem) : base(problem) => StatusCode = problem.Status;

    public override Task ExecuteResultAsync(ActionContext context)
    {
        ContentTypes.Clear();
        ContentTypes.Add(MediaType);
        return base.ExecuteResultAsync(context);
    }
}
