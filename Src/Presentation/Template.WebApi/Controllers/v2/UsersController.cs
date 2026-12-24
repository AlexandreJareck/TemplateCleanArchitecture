using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Template.Application.Common.Paging;
using Template.Application.Common.Results;
using Template.Application.Features.Access.Queries;
using Template.Application.Features.Access.Users;
using Template.Application.Interfaces.Access;
using Template.Application.Security;
using Template.WebApi.Infrastructure.Http;
using Template.WebApi.Infrastructure.Security;

namespace Template.WebApi.Controllers.v2;

/// <summary>User administration (USR-001..006) and lookup for manager and head assignment (ORG-006). Users are never deleted: block them instead.</summary>
/// <remarks>
/// Bodies with a password take no <c>Idempotency-Key</c>: the store keeps a hash of the body, and a password hash
/// without salt must not be stored. A repeated create answers 409 and a repeated reset answers 412.
/// </remarks>
[ApiVersion("2.0")]
[Route("api/v{version:apiVersion}/users")]
[StableProblemCodes]
[NoStoreSecurityHeaders]
[Produces("application/json")]
public sealed class UsersController(ISender sender, ApiResultMapper resultMapper) : MasterDataControllerBase(sender, resultMapper)
{
    /// <summary>Search users by user name or display name; ID, user name, display name, active flag and roles only.</summary>
    /// <param name="page">Page number, 1 or greater (default 1).</param>
    /// <param name="pageSize">Items per page, 1–100 (default 20).</param>
    /// <param name="q">Case-insensitive text matched against user name and display name.</param>
    /// <param name="isActive">Active flag filter.</param>
    /// <param name="role">Exact role name.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet]
    [HasPermission(Permissions.AccessUsersManage)]
    [ProblemCodes(ProblemCodes.Validation, ProblemCodes.SessionExpired, ProblemCodes.Forbidden)]
    [ProducesResponseType(typeof(PagedResult<UserListItem>), StatusCodes.Status200OK)]
    public Task<IActionResult> List([FromQuery] int? page, [FromQuery] int? pageSize, [FromQuery] string? q,
        [FromQuery] bool? isActive, [FromQuery] string? role, CancellationToken cancellationToken) =>
        SendAsync(new ListUsersQuery(page, pageSize, q, isActive, role), Ok, cancellationToken);

    /// <summary>Get one user with email and roles; the response carries its <c>ETag</c>.</summary>
    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.AccessUsersManage)]
    [ProblemCodes(ProblemCodes.NotFound, ProblemCodes.SessionExpired, ProblemCodes.Forbidden)]
    [ProducesResponseType(typeof(UserView), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
    public Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) =>
        SendAsync(new GetUserQuery(id), view => Versioned(view, view.Version), cancellationToken);

    /// <summary>Create an active user (USR-001, USR-002, USR-007).</summary>
    /// <remarks>
    /// Without <c>temporaryPassword</c> the user receives an e-mail with a link to choose the password; <c>email</c> is then
    /// required, and an installation without e-mail answers 503.
    /// </remarks>
    [HttpPost]
    [HasPermission(Permissions.AccessUsersManage)]
    [ProblemCodes(ProblemCodes.Validation, ProblemCodes.UserNameDuplicate, ProblemCodes.AccessLinkUnavailable, ProblemCodes.SessionExpired, ProblemCodes.Forbidden)]
    [ProducesResponseType(typeof(UserView), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public Task<IActionResult> Create([FromBody] CreateUserRequest request, CancellationToken cancellationToken) =>
        SendAsync(new CreateUserCommand(request.UserName, request.DisplayName, request.Email, request.TemporaryPassword, request.Roles),
            view => CreatedVersioned($"/api/v2/users/{view.UserId}", view, view.Version), cancellationToken);

    /// <summary>Change display name and email; the user name is immutable (USR-001). Requires <c>If-Match</c>.</summary>
    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.AccessUsersManage)]
    [ProblemCodes(ProblemCodes.Validation, ProblemCodes.NotFound, ProblemCodes.VersionMismatch, ProblemCodes.PreconditionRequired, ProblemCodes.SessionExpired,
        ProblemCodes.Forbidden)]
    [ProducesResponseType(typeof(UserView), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired, "application/problem+json")]
    public Task<IActionResult> Update(Guid id, [FromBody] UpdateUserRequest request, CancellationToken cancellationToken) =>
        SendAsync(new UpdateUserCommand(id, IfMatch, request.DisplayName, request.Email), view => Versioned(view, view.Version), cancellationToken);

    /// <summary>Replace the roles (USR-003, USR-004, USR-005); effective on the next request. Requires <c>If-Match</c>.</summary>
    [HttpPut("{id:guid}/roles")]
    [HasPermission(Permissions.AccessUsersManage)]
    [ProblemCodes(ProblemCodes.Validation, ProblemCodes.UserSelfAdministration, ProblemCodes.UserLastAdministrator, ProblemCodes.NotFound, ProblemCodes.VersionMismatch,
        ProblemCodes.PreconditionRequired, ProblemCodes.SessionExpired, ProblemCodes.Forbidden)]
    [ProducesResponseType(typeof(UserView), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired, "application/problem+json")]
    public Task<IActionResult> ChangeRoles(Guid id, [FromBody] ChangeUserRolesRequest request, CancellationToken cancellationToken) =>
        SendAsync(new ChangeUserRolesCommand(id, IfMatch, request.Roles), view => Versioned(view, view.Version), cancellationToken);

    /// <summary>Block sign-in and end every session, with reason (USR-004, USR-005, USR-006). Requires <c>If-Match</c> and <c>Idempotency-Key</c>.</summary>
    [HttpPost("{id:guid}/deactivate")]
    [HasPermission(Permissions.AccessUsersManage)]
    [RequireIdempotencyKey]
    [ProblemCodes(ProblemCodes.ReasonRequired, ProblemCodes.InvalidTransition, ProblemCodes.UserSelfAdministration, ProblemCodes.UserLastAdministrator, ProblemCodes.NotFound,
        ProblemCodes.VersionMismatch, ProblemCodes.PreconditionRequired, ProblemCodes.IdempotencyKeyRequired, ProblemCodes.IdempotencyKeyReused, ProblemCodes.IdempotencyInProgress,
        ProblemCodes.SessionExpired, ProblemCodes.Forbidden)]
    [ProducesResponseType(typeof(UserView), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired, "application/problem+json")]
    public Task<IActionResult> Deactivate(Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReasonRequest? request, CancellationToken cancellationToken) =>
        SendAsync(new DeactivateUserCommand(id, IfMatch, request?.Reason), view => Versioned(view, view.Version), cancellationToken);

    /// <summary>Allow sign-in again (optional reason). Requires <c>If-Match</c> and <c>Idempotency-Key</c>.</summary>
    [HttpPost("{id:guid}/reactivate")]
    [HasPermission(Permissions.AccessUsersManage)]
    [RequireIdempotencyKey]
    [ProblemCodes(ProblemCodes.InvalidTransition, ProblemCodes.UserSelfAdministration, ProblemCodes.NotFound, ProblemCodes.VersionMismatch, ProblemCodes.PreconditionRequired,
        ProblemCodes.IdempotencyKeyRequired, ProblemCodes.IdempotencyKeyReused, ProblemCodes.IdempotencyInProgress, ProblemCodes.SessionExpired, ProblemCodes.Forbidden)]
    [ProducesResponseType(typeof(UserView), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired, "application/problem+json")]
    public Task<IActionResult> Reactivate(Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReasonRequest? request, CancellationToken cancellationToken) =>
        SendAsync(new ReactivateUserCommand(id, IfMatch, request?.Reason), view => Versioned(view, view.Version), cancellationToken);

    /// <summary>Send a link by e-mail to choose a password (USR-007). The current password keeps working until then. Requires <c>Idempotency-Key</c>.</summary>
    [HttpPost("{id:guid}/access-link")]
    [HasPermission(Permissions.AccessUsersManage)]
    [RequireIdempotencyKey]
    [ProblemCodes(ProblemCodes.Validation, ProblemCodes.InvalidTransition, ProblemCodes.UserSelfAdministration, ProblemCodes.AccessLinkUnavailable, ProblemCodes.NotFound,
        ProblemCodes.IdempotencyKeyRequired, ProblemCodes.IdempotencyKeyReused, ProblemCodes.IdempotencyInProgress, ProblemCodes.SessionExpired, ProblemCodes.Forbidden)]
    [ProducesResponseType(typeof(UserView), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public Task<IActionResult> SendAccessLink(Guid id, CancellationToken cancellationToken) =>
        SendAsync(new SendAccessLinkCommand(id), view => Versioned(view, view.Version), cancellationToken);

    /// <summary>Turn off two-step sign-in for a person who lost the phone and the recovery codes, and end every session (USR-004, USR-008).</summary>
    /// <remarks>Requires a reason, <c>If-Match</c> and <c>Idempotency-Key</c>. The person signs in with the password alone and can turn it on again.</remarks>
    [HttpPost("{id:guid}/remove-two-step")]
    [HasPermission(Permissions.AccessUsersManage)]
    [RequireIdempotencyKey]
    [ProblemCodes(ProblemCodes.ReasonRequired, ProblemCodes.InvalidTransition, ProblemCodes.UserSelfAdministration, ProblemCodes.NotFound, ProblemCodes.VersionMismatch,
        ProblemCodes.PreconditionRequired, ProblemCodes.IdempotencyKeyRequired, ProblemCodes.IdempotencyKeyReused, ProblemCodes.IdempotencyInProgress,
        ProblemCodes.SessionExpired, ProblemCodes.Forbidden)]
    [ProducesResponseType(typeof(UserView), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired, "application/problem+json")]
    public Task<IActionResult> RemoveTwoStep(Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReasonRequest? request, CancellationToken cancellationToken) =>
        SendAsync(new RemoveTwoStepCommand(id, IfMatch, request?.Reason), view => Versioned(view, view.Version), cancellationToken);

    /// <summary>Set a new temporary password and end every session (USR-002, USR-004). Requires <c>If-Match</c>.</summary>
    [HttpPost("{id:guid}/reset-password")]
    [HasPermission(Permissions.AccessUsersManage)]
    [ProblemCodes(ProblemCodes.Validation, ProblemCodes.UserSelfAdministration, ProblemCodes.NotFound, ProblemCodes.VersionMismatch, ProblemCodes.PreconditionRequired,
        ProblemCodes.SessionExpired, ProblemCodes.Forbidden)]
    [ProducesResponseType(typeof(UserView), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired, "application/problem+json")]
    public Task<IActionResult> ResetPassword(Guid id, [FromBody] ResetUserPasswordRequest request, CancellationToken cancellationToken) =>
        SendAsync(new ResetUserPasswordCommand(id, IfMatch, request.TemporaryPassword), view => Versioned(view, view.Version), cancellationToken);
}
