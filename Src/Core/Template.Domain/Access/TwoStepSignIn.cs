using System;
using System.Collections.Generic;
using System.Linq;
using Template.Domain.Common;

namespace Template.Domain.Access;

/// <summary>Limits of the second sign-in step, version 1 (SEC-013..015).</summary>
public static class TwoStepPolicy
{
    public const int RecoveryCodeCount = 10;

    /// <summary>SEC-014: wrong codes in a row before the second step stops answering for <see cref="LockDuration"/>.</summary>
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(15);
}

/// <summary>
/// The authenticator app of one user (SEC-013). It exists from the moment the setup starts, protects the account only
/// after a first code confirms that the app has the key, and is deleted when the person or an administrator turns it
/// off. The key is stored encrypted and the recovery codes only as keyed hashes. Every accepted code changes the
/// version, so of two parallel uses of one code only one is saved.
/// </summary>
public sealed class TwoStepSignIn : VersionedAggregateRoot
{
    private List<string> _recoveryCodeHashes = [];

    private TwoStepSignIn()
    {
        ProtectedKey = string.Empty;
    }

    public Guid UserId => Id;
    public string ProtectedKey { get; private set; }
    public DateTime StartedAtUtc { get; private set; }

    /// <summary>Null while the setup waits for its first code.</summary>
    public DateTime? EnabledAtUtc { get; private set; }

    /// <summary>Time step of the last accepted code: a code never works twice (SEC-014).</summary>
    public long? LastUsedStep { get; private set; }
    public int FailedAttempts { get; private set; }
    public DateTime? LockedUntilUtc { get; private set; }
    public IReadOnlyList<string> RecoveryCodeHashes => _recoveryCodeHashes;

    public bool IsEnabled => EnabledAtUtc is not null;

    public static TwoStepSignIn Start(Guid userId, string protectedKey, DateTime nowUtc)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("The second step needs a user.", nameof(userId));
        var item = new TwoStepSignIn { Id = userId };
        item.SetKey(protectedKey, nowUtc);
        return item;
    }

    /// <summary>A new key for a setup that was not finished; the previous key stops being accepted.</summary>
    public void Restart(string protectedKey, DateTime nowUtc)
    {
        if (IsEnabled)
            throw new InvalidOperationException("The second step is already on.");
        SetKey(protectedKey, nowUtc);
        IncrementVersion();
    }

    public void Enable(long step, IEnumerable<string> recoveryCodeHashes, DateTime nowUtc)
    {
        if (IsEnabled)
            throw new InvalidOperationException("The second step is already on.");
        SetRecoveryCodes(recoveryCodeHashes);
        EnabledAtUtc = EnsureUtc(nowUtc);
        LastUsedStep = step;
        IncrementVersion();
    }

    public bool IsLocked(DateTime nowUtc) => nowUtc < LockedUntilUtc;

    /// <returns><c>false</c> when this code, or a later one, was already used.</returns>
    public bool TryUseStep(long step)
    {
        if (!IsEnabled || step <= LastUsedStep)
            return false;
        LastUsedStep = step;
        Accept();
        return true;
    }

    /// <summary>A recovery code works once.</summary>
    public bool TryUseRecoveryCode(string hash)
    {
        if (!IsEnabled || !_recoveryCodeHashes.Contains(hash))
            return false;
        _recoveryCodeHashes = _recoveryCodeHashes.Where(item => item != hash).ToList();
        Accept();
        return true;
    }

    public void RecordFailure(DateTime nowUtc)
    {
        if (++FailedAttempts >= TwoStepPolicy.MaxFailedAttempts)
        {
            FailedAttempts = 0;
            LockedUntilUtc = EnsureUtc(nowUtc) + TwoStepPolicy.LockDuration;
        }
        IncrementVersion();
    }

    /// <summary>Replaces every recovery code; the previous ones stop working.</summary>
    public void ReplaceRecoveryCodes(IEnumerable<string> hashes)
    {
        if (!IsEnabled)
            throw new InvalidOperationException("The second step is not on.");
        SetRecoveryCodes(hashes);
        IncrementVersion();
    }

    private void Accept()
    {
        FailedAttempts = 0;
        LockedUntilUtc = null;
        IncrementVersion();
    }

    private void SetKey(string protectedKey, DateTime nowUtc)
    {
        if (string.IsNullOrEmpty(protectedKey))
            throw new ArgumentException("The protected key is required.", nameof(protectedKey));
        ProtectedKey = protectedKey;
        StartedAtUtc = EnsureUtc(nowUtc);
    }

    private void SetRecoveryCodes(IEnumerable<string> hashes)
    {
        var list = hashes.Distinct(StringComparer.Ordinal).ToList();
        if (list.Count != TwoStepPolicy.RecoveryCodeCount || list.Any(hash => hash is not { Length: SessionFamily.HashLength }))
            throw new ArgumentException($"{TwoStepPolicy.RecoveryCodeCount} different hashes are required.", nameof(hashes));
        _recoveryCodeHashes = list;
    }

    private static DateTime EnsureUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : throw new ArgumentException("The instant must be UTC.", nameof(value));
}
