using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Template.Application.Common.Results;
using Template.Application.Features.Access;
using Template.Application.Features.Access.Links;
using Template.Application.Security;
using Template.WebApi.Infrastructure.Http;
using Template.WebApi.Infrastructure.Security;

namespace Template.WebApi.Controllers.v2;

/// <summary>User name or e-mail address of who forgot the password. It is never logged or echoed.</summary>
public sealed class RequestAccessLinkRequest : IRateLimitedLogin
{
    public string? Identifier { get; set; }

    string? IRateLimitedLogin.UserName => Identifier ?? string.Empty;

    public override string ToString() => nameof(RequestAccessLinkRequest);
}

public sealed class CheckAccessLinkRequest
{
    public string? Token { get; set; }

    public override string ToString() => nameof(CheckAccessLinkRequest);
}

public sealed class RedeemAccessLinkRequest
{
    public string? Token { get; set; }
    public string? Password { get; set; }

    public override string ToString() => nameof(RedeemAccessLinkRequest);
}

/// <summary>
/// Links sent by e-mail to choose a password without signing in (SEC-011, SEC-012). Tokens travel only in bodies, never
/// in a URL that a server or proxy records.
/// </summary>
/// <remarks>Bodies with a token or password take no <c>Idempotency-Key</c>, because the store keeps a hash of the body.</remarks>
[ApiVersion("2.0")]
[Route("api/v{version:apiVersion}/auth/access-links")]
[StableProblemCodes]
[NoStoreSecurityHeaders]
[Produces("application/json")]
public sealed class AccessLinksController(
    ISender sender, ApiResultMapper resultMapper, BrowserOriginValidator originValidator, BoundarySecurityAudit boundaryAudit) : BaseApiController
{
    /// <summary>Ask for a link by e-mail ("I forgot my password").</summary>
    /// <remarks>The answer is the same whether or not an account exists.</remarks>
    [HttpPost]
    [AllowAnonymous]
    [AuthenticationRateLimit(AuthenticationRateLimitPolicy.AccessLink)]
    [ProblemCodes(ProblemCodes.Validation, ProblemCodes.CsrfInvalid, ProblemCodes.RateLimited, ProblemCodes.AccessLinkUnavailable)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> Create([FromBody] RequestAccessLinkRequest request, CancellationToken cancellationToken)
    {
        if (!originValidator.IsAllowed(Request, required: false))
            return await OriginRejectedAsync();
        var result = await sender.Send(new RequestAccessLinkCommand(request.Identifier), cancellationToken);
        return resultMapper.ToActionResult(result, HttpContext, Accepted);
    }

    /// <summary>Whose link this is and until when it works; does not use it up.</summary>
    [HttpPost("check")]
    [AllowAnonymous]
    [AuthenticationRateLimit(AuthenticationRateLimitPolicy.AccessLink)]
    [ProblemCodes(ProblemCodes.Validation, ProblemCodes.AccessLinkInvalid, ProblemCodes.CsrfInvalid, ProblemCodes.RateLimited)]
    [ProducesResponseType(typeof(AccessLinkView), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status410Gone, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests, "application/problem+json")]
    public async Task<IActionResult> Check([FromBody] CheckAccessLinkRequest request, CancellationToken cancellationToken)
    {
        if (!originValidator.IsAllowed(Request, required: false))
            return await OriginRejectedAsync();
        var result = await sender.Send(new CheckAccessLinkQuery(request.Token), cancellationToken);
        return resultMapper.ToActionResult(result, HttpContext, () => Ok(result.Value));
    }

    /// <summary>Choose the password with a link. The link stops working and every session of the user ends.</summary>
    [HttpPost("redeem")]
    [AllowAnonymous]
    [AuthenticationRateLimit(AuthenticationRateLimitPolicy.AccessLink)]
    [ProblemCodes(ProblemCodes.Validation, ProblemCodes.AccessLinkInvalid, ProblemCodes.CsrfInvalid, ProblemCodes.RateLimited)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status410Gone, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests, "application/problem+json")]
    public async Task<IActionResult> Redeem([FromBody] RedeemAccessLinkRequest request, CancellationToken cancellationToken)
    {
        if (!originValidator.IsAllowed(Request, required: false))
            return await OriginRejectedAsync();
        var result = await sender.Send(new RedeemAccessLinkCommand(request.Token, request.Password), cancellationToken);
        return resultMapper.ToActionResult(result, HttpContext, NoContent);
    }

    private async Task<IActionResult> OriginRejectedAsync()
    {
        await boundaryAudit.RecordAsync(SecurityAuditActions.CsrfRejected, HttpContext, CorsSettings.Normalize(Request.Headers.Origin.ToString()) ?? "invalid-origin");
        return resultMapper.ToProblemResult(AccessErrors.CsrfInvalid, HttpContext);
    }
}
