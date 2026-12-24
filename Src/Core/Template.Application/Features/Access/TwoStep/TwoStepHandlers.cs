#nullable enable
using FluentValidation;
using MediatR;
using Template.Application.Common.Results;
using Template.Application.Features.Access.Commands;
using Template.Application.Features.Access.Users;
using Template.Application.Interfaces.Access;
using Template.Application.Services.Access;
using Template.Application.Services.MasterData;
using Template.Application.Wrappers;
using Template.Domain.Access;

namespace Template.Application.Features.Access.TwoStep;

public sealed record GetTwoStepQuery : IRequest<Result<TwoStepView>>;

public sealed record TwoStepView(bool IsAvailable, bool IsEnabled, DateTime? EnabledAt, int RecoveryCodesLeft);

/// <summary>SEC-013: proves the password again and creates the key of the authenticator app. The account is not protected yet.</summary>
public sealed record StartTwoStepCommand(string? Password) : IRequest<Result<TwoStepSetupView>>
{
    public override string ToString() => nameof(StartTwoStepCommand);
}

public sealed record TwoStepSetupView(string ManualKey, string Uri, string QrPath, int QrSize)
{
    public override string ToString() => nameof(TwoStepSetupView);
}

/// <summary>Turns the second step on with a first code of the app; answers the recovery codes, which are never shown again.</summary>
public sealed record EnableTwoStepCommand(string? Code) : IRequest<Result<RecoveryCodesView>>
{
    public override string ToString() => nameof(EnableTwoStepCommand);
}

public sealed record RecoveryCodesView(IReadOnlyList<string> RecoveryCodes)
{
    public override string ToString() => nameof(RecoveryCodesView);
}

/// <summary>SEC-015: new recovery codes, against a current code.</summary>
public sealed record ReplaceRecoveryCodesCommand(string? Code) : IRequest<Result<RecoveryCodesView>>
{
    public override string ToString() => nameof(ReplaceRecoveryCodesCommand);
}

/// <summary>Turns the second step off, against a current code.</summary>
public sealed record DisableTwoStepCommand(string? Code) : IRequest<Result>
{
    public override string ToString() => nameof(DisableTwoStepCommand);
}

public sealed class StartTwoStepCommandValidator : AbstractValidator<StartTwoStepCommand>
{
    public StartTwoStepCommandValidator() => RuleFor(command => command.Password).NotEmpty().MaximumLength(CreateSessionCommand.PasswordMaxLength);
}

public sealed class EnableTwoStepCommandValidator : AbstractValidator<EnableTwoStepCommand>
{
    public EnableTwoStepCommandValidator() => RuleFor(command => command.Code).NotEmpty().MaximumLength(TwoStepVerifier.CodeMaxLength);
}

public sealed class ReplaceRecoveryCodesCommandValidator : AbstractValidator<ReplaceRecoveryCodesCommand>
{
    public ReplaceRecoveryCodesCommandValidator() => RuleFor(command => command.Code).NotEmpty().MaximumLength(TwoStepVerifier.CodeMaxLength);
}

public sealed class DisableTwoStepCommandValidator : AbstractValidator<DisableTwoStepCommand>
{
    public DisableTwoStepCommandValidator() => RuleFor(command => command.Code).NotEmpty().MaximumLength(TwoStepVerifier.CodeMaxLength);
}

/// <summary>The second step of the signed-in person. Everybody manages only their own (SEC-013, SEC-015).</summary>
public sealed class TwoStepHandlers(
    ITwoStepRepository repository,
    ITwoStepCodes codes,
    TwoStepVerifier verifier,
    IAccountDirectory accounts,
    MasterDataWriter writer) :
    IRequestHandler<GetTwoStepQuery, Result<TwoStepView>>,
    IRequestHandler<StartTwoStepCommand, Result<TwoStepSetupView>>,
    IRequestHandler<EnableTwoStepCommand, Result<RecoveryCodesView>>,
    IRequestHandler<ReplaceRecoveryCodesCommand, Result<RecoveryCodesView>>,
    IRequestHandler<DisableTwoStepCommand, Result>
{
    public async Task<Result<TwoStepView>> Handle(GetTwoStepQuery request, CancellationToken cancellationToken)
    {
        if (writer.ActorId is not { } userId)
            return AccessErrors.NotAuthenticated;
        var item = await repository.FindAsync(userId, cancellationToken);
        return item is { IsEnabled: true }
            ? new TwoStepView(codes.IsAvailable, true, item.EnabledAtUtc, item.RecoveryCodeHashes.Count)
            : new TwoStepView(codes.IsAvailable, false, null, 0);
    }

    public async Task<Result<TwoStepSetupView>> Handle(StartTwoStepCommand request, CancellationToken cancellationToken)
    {
        if (writer.ActorId is not { } userId || await accounts.GetProfileAsync(userId, cancellationToken) is not { } profile)
            return AccessErrors.NotAuthenticated;
        if (!codes.IsAvailable)
            return TwoStepVerifier.Unavailable;
        // An open session is not enough to bind a device to the account: whoever does it must know the password.
        if (await accounts.VerifyCredentialsAsync(profile.UserName, request.Password!, cancellationToken) is null)
            return ApplicationError.Validation("password", "The password is invalid.");

        var item = await repository.FindAsync(userId, cancellationToken);
        if (item is { IsEnabled: true })
            return TwoStepVerifier.InvalidState("Enabled");
        var key = codes.CreateKey(userId, profile.UserName);
        if (item is null)
            repository.Add(TwoStepSignIn.Start(userId, key.ProtectedKey, writer.UtcNow));
        else
            item.Restart(key.ProtectedKey, writer.UtcNow);

        return await CommitAsync(cancellationToken) is { } error
            ? error
            : new TwoStepSetupView(key.ManualKey, key.Uri, key.QrPath, key.QrSize);
    }

    public async Task<Result<RecoveryCodesView>> Handle(EnableTwoStepCommand request, CancellationToken cancellationToken)
    {
        if (writer.ActorId is not { } userId)
            return AccessErrors.NotAuthenticated;
        if (!codes.IsAvailable)
            return TwoStepVerifier.Unavailable;
        if (await repository.FindAsync(userId, cancellationToken) is not { IsEnabled: false } item)
            return TwoStepVerifier.InvalidState("NotStarted");
        if (codes.FindStep(userId, item.ProtectedKey, TwoStepVerifier.Normalize(request.Code), writer.UtcNow) is not { } step)
            return TwoStepVerifier.InvalidNewCode;

        var created = codes.CreateRecoveryCodes(userId);
        item.Enable(step, created.Select(code => code.Hash), writer.UtcNow);
        Audit(TwoStepVerifier.Enabled, userId, "SEC-013");
        return await CommitAsync(cancellationToken) is { } error ? error : View(created);
    }

    public Task<Result<RecoveryCodesView>> Handle(ReplaceRecoveryCodesCommand request, CancellationToken cancellationToken) =>
        WithCodeAsync(request.Code, item =>
        {
            var created = codes.CreateRecoveryCodes(item.UserId);
            item.ReplaceRecoveryCodes(created.Select(code => code.Hash));
            Audit(TwoStepVerifier.RecoveryCodesReplaced, item.UserId, "SEC-015");
            return View(created);
        }, cancellationToken);

    public async Task<Result> Handle(DisableTwoStepCommand request, CancellationToken cancellationToken)
    {
        var result = await WithCodeAsync(request.Code, item =>
        {
            repository.Remove(item);
            Audit(TwoStepVerifier.Disabled, item.UserId, "SEC-015");
            return View([]);
        }, cancellationToken);
        return result.IsSuccess ? Result.Success() : result.Error!;
    }

    private async Task<Result<RecoveryCodesView>> WithCodeAsync(string? code, Func<TwoStepSignIn, RecoveryCodesView> change, CancellationToken cancellationToken)
    {
        if (writer.ActorId is not { } userId)
            return AccessErrors.NotAuthenticated;
        if (await repository.FindAsync(userId, cancellationToken) is not { IsEnabled: true } item)
            return TwoStepVerifier.InvalidState("Disabled");
        if (await verifier.VerifyAsync(item, code, cancellationToken) is { } error)
            // The person is signed in: a refused code must not look like the end of the session (401).
            return error.Code == ProblemCodes.TwoStepCodeInvalid ? TwoStepVerifier.InvalidNewCode : error;
        var view = change(item);
        return await CommitAsync(cancellationToken) is { } conflict ? conflict : view;
    }

    private static RecoveryCodesView View(IReadOnlyList<(string Code, string Hash)> created) => new([.. created.Select(code => code.Code)]);

    private void Audit(string action, Guid userId, string rule) => writer.Audit(action, UserAdministration.Resource, userId, ruleIds: [rule]);

    // A lost race means that a request of the same moment already used the code or changed the setup.
    private Task<ApplicationError?> CommitAsync(CancellationToken cancellationToken) =>
        writer.CommitAsync(_ => Task.FromResult<long?>(null), _ => TwoStepVerifier.InvalidState("Changed"), cancellationToken);
}
