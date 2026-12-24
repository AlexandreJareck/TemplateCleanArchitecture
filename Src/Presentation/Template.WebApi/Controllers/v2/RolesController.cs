using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Template.Application.Common.Results;
using Template.Application.Features.Access.Users;
using Template.Application.Interfaces.Access;
using Template.Application.Security;
using Template.WebApi.Infrastructure.Http;
using Template.WebApi.Infrastructure.Security;

namespace Template.WebApi.Controllers.v2;

/// <summary>Assignable roles and the permissions they group (USR-003). Read-only.</summary>
[ApiVersion("2.0")]
[Route("api/v{version:apiVersion}/roles")]
[StableProblemCodes]
[NoStoreSecurityHeaders]
[Produces("application/json")]
public sealed class RolesController(ISender sender, ApiResultMapper resultMapper) : MasterDataControllerBase(sender, resultMapper)
{
    /// <summary>List every role with its permissions, ordered by name.</summary>
    [HttpGet]
    [HasPermission(Permissions.AccessUsersManage)]
    [ProblemCodes(ProblemCodes.SessionExpired, ProblemCodes.Forbidden)]
    [ProducesResponseType(typeof(IReadOnlyList<RoleSummary>), StatusCodes.Status200OK)]
    public Task<IActionResult> List(CancellationToken cancellationToken) => SendAsync(new ListRolesQuery(), Ok, cancellationToken);
}
