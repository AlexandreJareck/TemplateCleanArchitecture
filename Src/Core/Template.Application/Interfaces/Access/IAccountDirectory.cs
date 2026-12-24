#nullable enable
namespace Template.Application.Interfaces.Access;

/// <summary>A user whose credentials were verified; the stamp is exposed only as a SHA-256 fingerprint.</summary>
public sealed record VerifiedAccount(Guid UserId, string SecurityStampFingerprint);

/// <summary>Approved current-user fields (SEC-009). No email, phone or other claim is exposed.</summary>
public sealed record AccountProfile(Guid UserId, string UserName, string? DisplayName, IReadOnlyList<string> Roles, bool MustChangePassword = false);

/// <summary>User shown by the assignment lookup (ORG-006): no email, phone or claim.</summary>
public sealed record UserSummary(Guid UserId, string UserName, string? DisplayName, bool IsActive);

/// <summary>User of the administration list; the roles are shown only there.</summary>
public sealed record UserListItem(Guid UserId, string UserName, string? DisplayName, bool IsActive, IReadOnlyList<string> Roles);

/// <summary>Optional filters of the user list: text in user name or display name, active flag and exact role name.</summary>
public sealed record UserSearch(string? Text = null, bool? IsActive = null, string? Role = null);

/// <summary>
/// Application-owned view of the user store. The Identity adapter implements it with ASP.NET Core Identity; no
/// Identity, claims or HTTP type crosses this port.
/// </summary>
public interface IAccountDirectory
{
    /// <summary>
    /// Verifies the user name and password of an active user without signing in and without rotating the security stamp. Returns
    /// <c>null</c> for an unknown user, a wrong password or a blocked user (USR-006) alike (no account enumeration).
    /// </summary>
    Task<VerifiedAccount?> VerifyCredentialsAsync(string userName, string password, CancellationToken cancellationToken);

    /// <summary>Current security-stamp fingerprint, or <c>null</c> when the user no longer exists.</summary>
    Task<string?> GetSecurityStampFingerprintAsync(Guid userId, CancellationToken cancellationToken);

    Task<AccountProfile?> GetProfileAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>ORG-006: the user exists and is not locked out.</summary>
    Task<bool> IsActiveUserAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Users that match <paramref name="search"/> (text is case-insensitive), ordered by
    /// user name and ID, for manager and head assignment (permission <c>access.users.manage</c>).
    /// </summary>
    Task<Common.Paging.PagedResult<UserListItem>> SearchUsersAsync(UserSearch search, Common.Paging.PageRequest page, CancellationToken cancellationToken);
}
