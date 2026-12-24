#nullable enable
using Template.Application.Common.Results;
using Template.Application.Features.Access.Users;
using Template.Application.Interfaces.Access;
using Template.Application.Services.MasterData;
using Template.Application.Wrappers;
using Template.Domain.Access;

namespace Template.Application.Services.Access;

/// <summary>
/// Checks a code of the second step (SEC-014). A wrong code is counted and saved here; an accepted one only changes the
/// aggregate, and the caller commits it together with what the code allowed.
/// </summary>
public sealed class TwoStepVerifier(ITwoStepCodes codes, MasterDataWriter writer)
{
    public const string Enabled = "access.two-step.enabled";
    public const string Disabled = "access.two-step.disabled";
    public const string Removed = "access.two-step.removed";
    public const string RecoveryCodesReplaced = "access.two-step.recovery-codes-replaced";
    public const string RecoveryCodeUsed = "access.two-step.recovery-code-used";
    public const string CodeRejected = "access.two-step.code-rejected";

    /// <summary>Room for a recovery code typed with spaces.</summary>
    public const int CodeMaxLength = 40;
    private const int AppCodeLength = 6;

    public static readonly ApplicationError Required = new(
        ProblemCodes.TwoStepRequired, ErrorCategory.Unauthorized, "A code of the authenticator app is required.", "SEC-013");

    public static readonly ApplicationError InvalidCode = new(
        ProblemCodes.TwoStepCodeInvalid, ErrorCategory.Unauthorized, "The code is wrong, expired or was already used.", "SEC-014");

    /// <summary>The same refusal for a person who is already signed in.</summary>
    public static readonly ApplicationError InvalidNewCode = new(
        ProblemCodes.TwoStepCodeInvalid, ErrorCategory.BusinessRule, "The code is wrong, expired or was already used.", "SEC-014");

    public static readonly ApplicationError Locked = new(
        ProblemCodes.TwoStepLocked, ErrorCategory.RateLimited, "Too many wrong codes; retry later.", "SEC-014");

    public static readonly ApplicationError Unavailable = new(
        ProblemCodes.TwoStepUnavailable, ErrorCategory.Unavailable, "Two-step sign-in is not configured in this installation.", "SEC-013");

    public static ApplicationError InvalidState(string currentState) => new(
        ProblemCodes.InvalidTransition, ErrorCategory.Conflict, "The second step is not in the state that this operation needs.", "SEC-013",
        new Dictionary<string, object?> { ["currentState"] = currentState });

    /// <summary>People copy codes with spaces and hyphens.</summary>
    public static string Normalize(string? code) =>
        new([.. (code ?? string.Empty).Where(character => !char.IsWhiteSpace(character) && character != '-')]);

    /// <returns><c>null</c> when the code was accepted.</returns>
    public async Task<ApplicationError?> VerifyAsync(TwoStepSignIn item, string? code, CancellationToken cancellationToken)
    {
        // Without the installation key no code can be checked. The account stays closed instead of losing its second step.
        if (!codes.IsAvailable)
            return Unavailable;
        var typed = Normalize(code);
        if (typed.Length == 0)
            return Required;
        if (item.IsLocked(writer.UtcNow))
            return Locked;

        if (typed.Length == AppCodeLength)
        {
            if (codes.FindStep(item.UserId, item.ProtectedKey, typed, writer.UtcNow) is { } step && item.TryUseStep(step))
                return null;
        }
        else if (codes.HashRecoveryCode(item.UserId, typed) is { } hash && item.TryUseRecoveryCode(hash))
        {
            writer.Audit(RecoveryCodeUsed, UserAdministration.Resource, item.UserId, ruleIds: ["SEC-015"], actorId: item.UserId);
            return null;
        }

        item.RecordFailure(writer.UtcNow);
        writer.Audit(CodeRejected, UserAdministration.Resource, item.UserId, ruleIds: ["SEC-014"], actorId: item.UserId);
        await writer.CommitAsync(_ => Task.FromResult<long?>(null), null, cancellationToken);
        return item.IsLocked(writer.UtcNow) ? Locked : InvalidCode;
    }
}
