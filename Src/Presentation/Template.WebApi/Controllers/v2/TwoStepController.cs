using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Template.Application.Common.Results;
using Template.Application.Features.Access.TwoStep;
using Template.WebApi.Infrastructure.Http;
using Template.WebApi.Infrastructure.Security;

namespace Template.WebApi.Controllers.v2;

public sealed class StartTwoStepRequest
{
    public string? Password { get; set; }

    public override string ToString() => nameof(StartTwoStepRequest);
}

public sealed class TwoStepCodeRequest
{
    public string? Code { get; set; }

    public override string ToString() => nameof(TwoStepCodeRequest);
}

/// <summary>Two-step sign-in of the current user with an authenticator app (SEC-013..015). Nobody reads or changes the setup of another person here.</summary>
/// <remarks>Bodies with a password or code take no <c>Idempotency-Key</c>, because the store keeps a hash of the body.</remarks>
[ApiVersion("2.0")]
[Route("api/v{version:apiVersion}/account/two-step")]
[StableProblemCodes]
[NoStoreSecurityHeaders]
[Produces("application/json")]
public sealed class TwoStepController(ISender sender, ApiResultMapper resultMapper) : BaseApiController
{
    /// <summary>Whether the second step is on and how many recovery codes are left.</summary>
    [HttpGet]
    [Authorize]
    [ProblemCodes(ProblemCodes.SessionExpired)]
    [ProducesResponseType(typeof(TwoStepView), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetTwoStepQuery(), cancellationToken);
        return resultMapper.ToActionResult(result, HttpContext, () => Ok(result.Value));
    }

    /// <summary>Create the key for the authenticator app. The account is protected only after <c>enable</c>.</summary>
    /// <remarks>Asks for the password again. A repeated setup replaces the key of the previous one.</remarks>
    [HttpPost("setup")]
    [Authorize]
    [ProblemCodes(ProblemCodes.Validation, ProblemCodes.InvalidTransition, ProblemCodes.TwoStepUnavailable, ProblemCodes.SessionExpired)]
    [ProducesResponseType(typeof(TwoStepSetupView), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> Start([FromBody] StartTwoStepRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new StartTwoStepCommand(request.Password), cancellationToken);
        return resultMapper.ToActionResult(result, HttpContext, () => Ok(result.Value));
    }

    /// <summary>Turn the second step on with a first code. The recovery codes of the answer are never shown again.</summary>
    [HttpPost("enable")]
    [Authorize]
    [ProblemCodes(ProblemCodes.Validation, ProblemCodes.InvalidTransition, ProblemCodes.TwoStepCodeInvalid, ProblemCodes.TwoStepUnavailable, ProblemCodes.SessionExpired)]
    [ProducesResponseType(typeof(RecoveryCodesView), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> Enable([FromBody] TwoStepCodeRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new EnableTwoStepCommand(request.Code), cancellationToken);
        return resultMapper.ToActionResult(result, HttpContext, () => Ok(result.Value));
    }

    /// <summary>Replace every recovery code, against a current code.</summary>
    [HttpPost("recovery-codes")]
    [Authorize]
    [ProblemCodes(ProblemCodes.Validation, ProblemCodes.InvalidTransition, ProblemCodes.TwoStepCodeInvalid, ProblemCodes.TwoStepLocked, ProblemCodes.TwoStepUnavailable,
        ProblemCodes.VersionMismatch, ProblemCodes.SessionExpired)]
    [ProducesResponseType(typeof(RecoveryCodesView), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> ReplaceRecoveryCodes([FromBody] TwoStepCodeRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new ReplaceRecoveryCodesCommand(request.Code), cancellationToken);
        return resultMapper.ToActionResult(result, HttpContext, () => Ok(result.Value));
    }

    /// <summary>Turn the second step off, against a current code or a recovery code.</summary>
    [HttpPost("disable")]
    [Authorize]
    [ProblemCodes(ProblemCodes.Validation, ProblemCodes.InvalidTransition, ProblemCodes.TwoStepCodeInvalid, ProblemCodes.TwoStepLocked, ProblemCodes.TwoStepUnavailable,
        ProblemCodes.VersionMismatch, ProblemCodes.SessionExpired)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> Disable([FromBody] TwoStepCodeRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new DisableTwoStepCommand(request.Code), cancellationToken);
        return resultMapper.ToActionResult(result, HttpContext, NoContent);
    }
}
