using System;
using Template.Domain.Common;

namespace Template.Domain.Access;

public enum AccessLinkPurpose
{
    /// <summary>The person has not chosen a password yet (USR-007).</summary>
    FirstAccess,
    PasswordReset
}

/// <summary>Lifetimes of access links, version 1 (SEC-011).</summary>
public static class AccessLinkPolicy
{
    public static readonly TimeSpan FirstAccessLifetime = TimeSpan.FromDays(3);
    public static readonly TimeSpan PasswordResetLifetime = TimeSpan.FromMinutes(30);

    /// <summary>SEC-012: an anonymous request inside this interval sends nothing, so nobody can flood a mailbox.</summary>
    public static readonly TimeSpan RequestInterval = TimeSpan.FromMinutes(5);

    public static TimeSpan LifetimeOf(AccessLinkPurpose purpose) =>
        purpose == AccessLinkPurpose.FirstAccess ? FirstAccessLifetime : PasswordResetLifetime;
}

/// <summary>
/// The only link with which a user can choose a password without signing in (SEC-011). Each user has at most one: a new
/// request replaces it. The token exists only in the e-mail; here is its hash, set when the message is composed. The
/// link works once, until it expires, and only while the security stamp of the user is the one of the request.
/// </summary>
public sealed class AccessLink : VersionedAggregateRoot
{
    private AccessLink()
    {
        SecurityStampFingerprint = string.Empty;
    }

    public Guid UserId => Id;
    public AccessLinkPurpose Purpose { get; private set; }

    /// <summary>Identifies the current request, so the e-mail of a replaced one is recognized as obsolete.</summary>
    public Guid RequestId { get; private set; }
    public DateTime RequestedAtUtc { get; private set; }
    public string SecurityStampFingerprint { get; private set; }
    public string? TokenHash { get; private set; }
    public DateTime? ExpiresAtUtc { get; private set; }

    /// <summary>When the link was used or withdrawn.</summary>
    public DateTime? ClosedAtUtc { get; private set; }

    public static AccessLink Request(Guid userId, AccessLinkPurpose purpose, string securityStampFingerprint, DateTime nowUtc)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("An access link needs a user.", nameof(userId));
        var link = new AccessLink { Id = userId };
        link.Start(purpose, securityStampFingerprint, nowUtc);
        return link;
    }

    /// <summary>Replaces the previous request; its token stops working at once.</summary>
    public void Renew(AccessLinkPurpose purpose, string securityStampFingerprint, DateTime nowUtc)
    {
        Start(purpose, securityStampFingerprint, nowUtc);
        IncrementVersion();
    }

    public bool WasRequestedRecently(DateTime nowUtc) => ClosedAtUtc is null && nowUtc < RequestedAtUtc + AccessLinkPolicy.RequestInterval;

    /// <summary>The message of <paramref name="requestId"/> still makes sense: not replaced, closed or too late.</summary>
    public bool IsAwaited(Guid requestId, DateTime nowUtc) =>
        RequestId == requestId && ClosedAtUtc is null && nowUtc < RequestedAtUtc + AccessLinkPolicy.LifetimeOf(Purpose);

    /// <summary>Stores the hash of a new token. A repeated attempt to send replaces the token of the previous one.</summary>
    public void Issue(string tokenHash, DateTime nowUtc)
    {
        EnsureHash(tokenHash, nameof(tokenHash));
        if (!IsAwaited(RequestId, nowUtc))
            throw new InvalidOperationException("The access link is no longer awaited.");
        TokenHash = tokenHash;
        ExpiresAtUtc = nowUtc + AccessLinkPolicy.LifetimeOf(Purpose);
        IncrementVersion();
    }

    public bool IsUsable(string? currentStampFingerprint, DateTime nowUtc) =>
        ClosedAtUtc is null && TokenHash is not null && nowUtc < ExpiresAtUtc && SecurityStampFingerprint == currentStampFingerprint;

    /// <summary>Ends the link after its use, or when the account changed; the hash is forgotten.</summary>
    public void Close(DateTime nowUtc)
    {
        if (ClosedAtUtc is not null)
            return;
        ClosedAtUtc = nowUtc;
        TokenHash = null;
        IncrementVersion();
    }

    private void Start(AccessLinkPurpose purpose, string securityStampFingerprint, DateTime nowUtc)
    {
        EnsureHash(securityStampFingerprint, nameof(securityStampFingerprint));
        if (nowUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("The instant must be UTC.", nameof(nowUtc));
        Purpose = purpose;
        RequestId = Guid.NewGuid();
        RequestedAtUtc = nowUtc;
        SecurityStampFingerprint = securityStampFingerprint;
        TokenHash = null;
        ExpiresAtUtc = null;
        ClosedAtUtc = null;
    }

    private static void EnsureHash(string value, string parameterName)
    {
        if (value is not { Length: SessionFamily.HashLength })
            throw new ArgumentException("A SHA-256 value in hexadecimal is required.", parameterName);
    }
}
