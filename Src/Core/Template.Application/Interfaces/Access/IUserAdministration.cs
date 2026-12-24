#nullable enable
using Template.Application.Common.Results;

namespace Template.Application.Interfaces.Access;

/// <summary>A user as seen by user administration. The email is shown only there; no hash or security stamp crosses this port.</summary>
public sealed record UserAccount(
    Guid UserId,
    string UserName,
    string? DisplayName,
    string? Email,
    bool IsActive,
    bool MustChangePassword,
    IReadOnlyList<string> Roles,
    DateTime CreatedAtUtc,
    long Version);

/// <summary>A role that can be assigned and the permissions it groups.</summary>
public sealed record RoleSummary(string Name, IReadOnlyList<string> Permissions);

public sealed record NewUserAccount(string UserName, string DisplayName, string? Email, string? TemporaryPassword, IReadOnlyList<string> Roles)
{
    // Keeps the password out of logs and exception messages that format the record.
    public override string ToString() => nameof(NewUserAccount);
}

/// <summary>
/// User administration (USR-001..006) over the Identity store. Every change runs inside
/// <see cref="ExecuteAsync{T}"/>; expected failures of the store come back as <see cref="ApplicationError"/>.
/// </summary>
public interface IUserAdministration
{
    Task<UserAccount?> FindAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Assignable roles ordered by name.</summary>
    Task<IReadOnlyList<RoleSummary>> ListRolesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Runs <paramref name="change"/> alone (no other administration change overlaps it) in one Identity transaction,
    /// committed only when it succeeds. The audit commit belongs inside: when it fails, the change is rolled back.
    /// </summary>
    Task<Result<T>> ExecuteAsync<T>(Func<CancellationToken, Task<Result<T>>> change, CancellationToken cancellationToken);

    /// <summary>
    /// SEC-012: the user with this user name; otherwise the users with this e-mail address, which need not be unique
    /// (a few at most).
    /// </summary>
    Task<IReadOnlyList<UserAccount>> FindForRecoveryAsync(string identifier, CancellationToken cancellationToken);

    /// <summary>USR-005: another active user holds <c>access.users.manage</c>.</summary>
    Task<bool> AnyOtherActiveAdministratorAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Without a temporary password nobody can sign in until the owner chooses one with an access link (USR-007).</summary>
    Task<Result<Guid>> CreateAsync(NewUserAccount account, CancellationToken cancellationToken);

    Task<ApplicationError?> UpdateProfileAsync(Guid userId, string displayName, string? email, CancellationToken cancellationToken);

    Task<ApplicationError?> SetRolesAsync(Guid userId, IReadOnlyList<string> roles, CancellationToken cancellationToken);

    /// <summary>Blocks or unblocks sign-in. Blocking also invalidates every token already issued.</summary>
    Task<ApplicationError?> SetActiveAsync(Guid userId, bool active, CancellationToken cancellationToken);

    /// <summary>Sets a temporary password that must be changed (USR-002) and invalidates every token already issued.</summary>
    Task<ApplicationError?> ResetPasswordAsync(Guid userId, string temporaryPassword, CancellationToken cancellationToken);

    /// <summary>
    /// SEC-011: the password the owner chose with a link sent to the address, which is thereby confirmed. It differs from
    /// a temporary one (USR-002) and invalidates every token already issued.
    /// </summary>
    Task<ApplicationError?> SetPasswordAsync(Guid userId, string password, CancellationToken cancellationToken);
}
