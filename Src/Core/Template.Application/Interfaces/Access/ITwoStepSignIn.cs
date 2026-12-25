#nullable enable
using Template.Domain.Access;

namespace Template.Application.Interfaces.Access;

/// <summary>The authenticator app of each user, at most one (SEC-013).</summary>
public interface ITwoStepRepository
{
    Task<TwoStepSignIn?> FindAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Whether the account asks for a second step; a setup that was not finished does not count.</summary>
    Task<bool> IsEnabledAsync(Guid userId, CancellationToken cancellationToken);

    void Add(TwoStepSignIn item);

    void Remove(TwoStepSignIn item);
}

/// <summary>
/// A new key as the person needs it, shown only during the setup: text to type, address for an app on the same device
/// and the QR code as an SVG path on a square of <paramref name="QrSize"/> units, margin included.
/// </summary>
public sealed record TwoStepKey(string ProtectedKey, string ManualKey, string Uri, string QrPath, int QrSize)
{
    public override string ToString() => nameof(TwoStepKey);
}

/// <summary>
/// Cryptography of the second step (SEC-013): RFC 6238 codes, encryption of the stored key and keyed hashes of the
/// recovery codes. Implemented in Infrastructure.Identity so that no key material reaches Application or Persistence.
/// </summary>
public interface ITwoStepCodes
{
    /// <summary><c>false</c> when this installation has no key to protect the authenticator keys.</summary>
    bool IsAvailable { get; }

    TwoStepKey CreateKey(Guid userId, string userName);

    /// <summary>Time step of a valid code (the current one or a neighbour), or <c>null</c>.</summary>
    long? FindStep(Guid userId, string protectedKey, string code, DateTime nowUtc);

    IReadOnlyList<(string Code, string Hash)> CreateRecoveryCodes(Guid userId);

    /// <summary>Hash of a typed recovery code, or <c>null</c> when it cannot be one.</summary>
    string? HashRecoveryCode(Guid userId, string code);
}
