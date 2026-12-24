#nullable enable
using MediatR;
using Template.Application.Common.Paging;
using Template.Application.Common.Results;
using Template.Application.Interfaces.Access;
using Template.Application.Services.MasterData;

namespace Template.Application.Features.Access.Queries;

/// <summary>
/// User list for administration and for cost-center manager and department head assignment (ORG-006, permission
/// <c>access.users.manage</c>). Returns ID, user name, display name, active flag and roles only.
/// </summary>
public sealed record ListUsersQuery(int? Page = null, int? PageSize = null, string? Q = null, bool? IsActive = null, string? Role = null) : IRequest<Result<PagedResult<UserListItem>>>;

public sealed class ListUsersQueryHandler(IAccountDirectory accounts) : IRequestHandler<ListUsersQuery, Result<PagedResult<UserListItem>>>
{
    public async Task<Result<PagedResult<UserListItem>>> Handle(ListUsersQuery request, CancellationToken cancellationToken)
    {
        var page = PageRequest.Create(request.Page, request.PageSize, null, ["userName"], "userName");
        if (!page.IsSuccess)
            return page.Error!;
        if (MasterDataQueries.InvalidQ(request.Q) is { } invalidQ)
            return invalidQ;

        return await accounts.SearchUsersAsync(
            new UserSearch(MasterDataQueries.Trim(request.Q), request.IsActive, MasterDataQueries.Trim(request.Role)), page.Value, cancellationToken);
    }
}
