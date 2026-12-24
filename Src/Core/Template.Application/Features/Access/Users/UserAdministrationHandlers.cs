#nullable enable
using MediatR;
using Template.Application.Common.Concurrency;
using Template.Application.Common.Results;
using Template.Application.Features.Access.Links;
using Template.Application.Interfaces.Access;
using Template.Application.Security;
using Template.Application.Services.Access;
using Template.Application.Services.MasterData;
using Template.Application.Wrappers;
using Template.Domain.Access;
using Template.Domain.Auditing;
using Template.Domain.Common;

namespace Template.Application.Features.Access.Users;

/// <summary>
/// User administration (USR-001..006), permission <c>access.users.manage</c>. Users live in the Identity database and
/// audit records in the application database, so the audit record is committed inside the Identity transaction: a
/// change is never kept without its record.
/// </summary>
public sealed class UserCommandHandlers(
    IUserAdministration users,
    ISessionRevocationService sessions,
    AccessLinkService accessLinks,
    ITwoStepRepository twoStep,
    MasterDataWriter writer) :
    IRequestHandler<CreateUserCommand, Result<UserView>>,
    IRequestHandler<UpdateUserCommand, Result<UserView>>,
    IRequestHandler<ChangeUserRolesCommand, Result<UserView>>,
    IRequestHandler<DeactivateUserCommand, Result<UserView>>,
    IRequestHandler<ReactivateUserCommand, Result<UserView>>,
    IRequestHandler<ResetUserPasswordCommand, Result<UserView>>,
    IRequestHandler<SendAccessLinkCommand, Result<UserView>>,
    IRequestHandler<RemoveTwoStepCommand, Result<UserView>>
{
    private const string Active = "Active";
    private const string Inactive = "Inactive";

    public Task<Result<UserView>> Handle(CreateUserCommand request, CancellationToken cancellationToken) =>
        users.ExecuteAsync<UserView>(async token =>
        {
            if (request.TemporaryPassword is null && !accessLinks.IsAvailable)
                return AccessLinkService.Unavailable;
            var (roles, error) = await ResolveRolesAsync(request.Roles ?? [], token);
            if (error is not null)
                return error;

            var created = await users.CreateAsync(
                new NewUserAccount(request.UserName!.Trim(), request.DisplayName!.Trim(), MasterDataQueries.Trim(request.Email), request.TemporaryPassword, roles.Names), token);
            if (!created.IsSuccess)
                return created.Error!;

            writer.Audit(UserAdministration.Created, UserAdministration.Resource, created.Value, toState: Active,
                ruleIds: ["USR-001", request.TemporaryPassword is null ? "USR-007" : "USR-002"], details: Details(("roles", roles.Names)));
            if (request.TemporaryPassword is null)
                await accessLinks.RequestAsync((await users.FindAsync(created.Value, token))!, spaced: false, token);
            return await CommitAsync(created.Value, token);
        }, cancellationToken);

    public Task<Result<UserView>> Handle(UpdateUserCommand request, CancellationToken cancellationToken) =>
        ChangeAsync(request.Id, request.ExpectedVersion, allowSelf: true, async (user, token) =>
        {
            var name = request.DisplayName!.Trim();
            var email = MasterDataQueries.Trim(request.Email);
            var fields = new List<string>();
            if (name != user.DisplayName)
                fields.Add("displayName");
            if (email != user.Email)
                fields.Add("email");
            if (fields.Count == 0)
                return await ViewAsync(user, token);

            if (await users.UpdateProfileAsync(user.UserId, name, email, token) is { } error)
                return error;
            // A link sent to the previous address must not open this account.
            if (fields.Contains("email"))
                await accessLinks.CloseAsync(user.UserId, token);
            // Field names only: a name or address never enters the audit trail (AUD-003).
            writer.Audit(UserAdministration.Updated, UserAdministration.Resource, user.UserId, ruleIds: ["USR-001"], details: Details(("fields", fields)));
            return await CommitAsync(user.UserId, token);
        }, cancellationToken);

    public Task<Result<UserView>> Handle(ChangeUserRolesCommand request, CancellationToken cancellationToken) =>
        ChangeAsync(request.Id, request.ExpectedVersion, allowSelf: false, async (user, token) =>
        {
            var (roles, error) = await ResolveRolesAsync(request.Roles!, token);
            if (error is not null)
                return error;

            var added = roles.Names.Except(user.Roles, StringComparer.Ordinal).ToArray();
            var removed = user.Roles.Except(roles.Names, StringComparer.Ordinal).ToArray();
            if (added.Length == 0 && removed.Length == 0)
                return await ViewAsync(user, token);
            if (!roles.ManageUsers && await IsLastAdministratorAsync(user, token))
                return UserAdministration.LastAdministrator;

            if (await users.SetRolesAsync(user.UserId, roles.Names, token) is { } failure)
                return failure;
            writer.Audit(UserAdministration.RolesChanged, UserAdministration.Resource, user.UserId, ruleIds: ["USR-003"],
                details: Details(("addedRoles", added), ("removedRoles", removed)));
            return await CommitAsync(user.UserId, token);
        }, cancellationToken);

    public Task<Result<UserView>> Handle(DeactivateUserCommand request, CancellationToken cancellationToken) =>
        ChangeAsync(request.Id, request.ExpectedVersion, allowSelf: false, async (user, token) =>
        {
            if (!user.IsActive)
                return UserAdministration.InvalidTransition(Inactive);
            if (MasterDataRules.NormalizeReason(request.Reason) is not { } reason)
                return UserAdministration.ReasonRequired;
            if (await IsLastAdministratorAsync(user, token))
                return UserAdministration.LastAdministrator;

            if (await users.SetActiveAsync(user.UserId, active: false, token) is { } error)
                return error;
            await sessions.RevokeAllAsync(user.UserId, SessionRevocationReason.AccountDeactivated, token, writer.ActorId);
            await accessLinks.CloseAsync(user.UserId, token);
            writer.Audit(UserAdministration.Deactivated, UserAdministration.Resource, user.UserId, Active, Inactive, reason, ["USR-006"]);
            return await CommitAsync(user.UserId, token);
        }, cancellationToken);

    public Task<Result<UserView>> Handle(ReactivateUserCommand request, CancellationToken cancellationToken) =>
        ChangeAsync(request.Id, request.ExpectedVersion, allowSelf: false, async (user, token) =>
        {
            if (user.IsActive)
                return UserAdministration.InvalidTransition(Active);

            if (await users.SetActiveAsync(user.UserId, active: true, token) is { } error)
                return error;
            writer.Audit(UserAdministration.Reactivated, UserAdministration.Resource, user.UserId, Inactive, Active,
                MasterDataRules.NormalizeReason(request.Reason), ["USR-006"]);
            return await CommitAsync(user.UserId, token);
        }, cancellationToken);

    public Task<Result<UserView>> Handle(ResetUserPasswordCommand request, CancellationToken cancellationToken) =>
        ChangeAsync(request.Id, request.ExpectedVersion, allowSelf: false, async (user, token) =>
        {
            if (await users.ResetPasswordAsync(user.UserId, request.TemporaryPassword!, token) is { } error)
                return error;
            await sessions.RevokeAllAsync(user.UserId, SessionRevocationReason.PasswordReset, token, writer.ActorId);
            await accessLinks.CloseAsync(user.UserId, token);
            writer.Audit(UserAdministration.PasswordReset, UserAdministration.Resource, user.UserId, ruleIds: ["USR-002"]);
            return await CommitAsync(user.UserId, token);
        }, cancellationToken);

    public Task<Result<UserView>> Handle(SendAccessLinkCommand request, CancellationToken cancellationToken) =>
        users.ExecuteAsync<UserView>(async token =>
        {
            if (!accessLinks.IsAvailable)
                return AccessLinkService.Unavailable;
            if (await users.FindAsync(request.Id, token) is not { } user)
                return UserAdministration.NotFound;
            if (user.UserId == writer.ActorId)
                return UserAdministration.SelfAdministration;
            if (!user.IsActive)
                return UserAdministration.InvalidTransition(Inactive);
            if (string.IsNullOrEmpty(user.Email))
                return ApplicationError.Validation("email", "An e-mail address is required to send the access link.");
            await accessLinks.RequestAsync(user, spaced: false, token);
            return await CommitAsync(user.UserId, token);
        }, cancellationToken);

    public Task<Result<UserView>> Handle(RemoveTwoStepCommand request, CancellationToken cancellationToken) =>
        ChangeAsync(request.Id, request.ExpectedVersion, allowSelf: false, async (user, token) =>
        {
            if (MasterDataRules.NormalizeReason(request.Reason) is not { } reason)
                return UserAdministration.ReasonRequired;
            if (await twoStep.FindAsync(user.UserId, token) is not { IsEnabled: true })
                return TwoStepVerifier.InvalidState("Disabled");

            // The revocation commits and may reload tracked state after a conflict, so the removal comes after it.
            await sessions.RevokeAllAsync(user.UserId, SessionRevocationReason.TwoStepRemoved, token, writer.ActorId);
            if (await twoStep.FindAsync(user.UserId, token) is { } item)
                twoStep.Remove(item);
            writer.Audit(TwoStepVerifier.Removed, UserAdministration.Resource, user.UserId, reason: reason, ruleIds: ["USR-008"]);
            return await CommitAsync(user.UserId, token);
        }, cancellationToken);

    /// <summary>Loads the user and checks version and self-administration (USR-004) inside the serialized transaction.</summary>
    private Task<Result<UserView>> ChangeAsync(
        Guid id, long? expectedVersion, bool allowSelf, Func<UserAccount, CancellationToken, Task<Result<UserView>>> change, CancellationToken cancellationToken) =>
        users.ExecuteAsync(async token =>
        {
            var user = await users.FindAsync(id, token);
            if (user is null)
                return UserAdministration.NotFound;
            if (!allowSelf && user.UserId == writer.ActorId)
                return UserAdministration.SelfAdministration;
            if (VersionPrecondition.Check(expectedVersion, user.Version) is { } precondition)
                return precondition;
            return await change(user, token);
        }, cancellationToken);

    /// <summary>USR-005. A user without the permission, or already blocked, is never the last administrator.</summary>
    private async Task<bool> IsLastAdministratorAsync(UserAccount user, CancellationToken cancellationToken)
    {
        if (!user.IsActive || !GrantsUserManagement(await users.ListRolesAsync(cancellationToken), user.Roles))
            return false;
        return !await users.AnyOtherActiveAdministratorAsync(user.UserId, cancellationToken);
    }

    private async Task<((IReadOnlyList<string> Names, bool ManageUsers) Roles, ApplicationError? Error)> ResolveRolesAsync(
        IReadOnlyList<string> requested, CancellationToken cancellationToken)
    {
        var known = await users.ListRolesAsync(cancellationToken);
        var names = requested.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return names.All(name => known.Any(role => role.Name == name))
            ? ((names, GrantsUserManagement(known, names)), null)
            : (([], false), ApplicationError.Validation("roles", "A role does not exist."));
    }

    private static bool GrantsUserManagement(IReadOnlyList<RoleSummary> known, IReadOnlyList<string> names) =>
        known.Any(role => names.Contains(role.Name) && role.Permissions.Contains(Permissions.AccessUsersManage));

    private async Task<Result<UserView>> CommitAsync(Guid userId, CancellationToken cancellationToken) =>
        await writer.CommitAsync(_ => Task.FromResult<long?>(null), null, cancellationToken) is { } error
            ? error
            : await ViewAsync((await users.FindAsync(userId, cancellationToken))!, cancellationToken);

    private async Task<UserView> ViewAsync(UserAccount user, CancellationToken cancellationToken) =>
        UserView.From(user, await twoStep.IsEnabledAsync(user.UserId, cancellationToken));

    private static Dictionary<string, string> Details(params (string Key, IReadOnlyCollection<string> Values)[] entries) =>
        entries.Where(entry => entry.Values.Count > 0).ToDictionary(entry => entry.Key, entry =>
        {
            var text = string.Join(',', entry.Values);
            return text.Length <= AuditRecord.DetailValueMaxLength ? text : text[..AuditRecord.DetailValueMaxLength];
        });
}

public sealed class UserQueryHandlers(IUserAdministration users, ITwoStepRepository twoStep) :
    IRequestHandler<GetUserQuery, Result<UserView>>,
    IRequestHandler<ListRolesQuery, Result<IReadOnlyList<RoleSummary>>>
{
    public async Task<Result<UserView>> Handle(GetUserQuery request, CancellationToken cancellationToken) =>
        await users.FindAsync(request.Id, cancellationToken) is { } user
            ? UserView.From(user, await twoStep.IsEnabledAsync(user.UserId, cancellationToken))
            : UserAdministration.NotFound;

    public async Task<Result<IReadOnlyList<RoleSummary>>> Handle(ListRolesQuery request, CancellationToken cancellationToken) =>
        Result<IReadOnlyList<RoleSummary>>.Success(await users.ListRolesAsync(cancellationToken));
}
