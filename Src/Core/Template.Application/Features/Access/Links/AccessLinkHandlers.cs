#nullable enable
using System.Diagnostics;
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

namespace Template.Application.Features.Access.Links;

/// <summary>SEC-012: "I forgot my password" by user name or e-mail. The answer never says whether an account exists.</summary>
public sealed record RequestAccessLinkCommand(string? Identifier) : IRequest<Result>
{
    // Keeps the user name or address out of logs that format the record.
    public override string ToString() => nameof(RequestAccessLinkCommand);
}

/// <summary>What the page of a link shows before the password is chosen. It does not use the link up.</summary>
public sealed record CheckAccessLinkQuery(string? Token) : IRequest<Result<AccessLinkView>>
{
    public override string ToString() => nameof(CheckAccessLinkQuery);
}

public sealed record AccessLinkView(string UserName, string Purpose, DateTime ExpiresAt);

/// <summary>SEC-011: chooses the password with a link, which then stops working; every session of the user ends.</summary>
public sealed record RedeemAccessLinkCommand(string? Token, string? Password) : IRequest<Result>
{
    public override string ToString() => nameof(RedeemAccessLinkCommand);
}

public sealed class RequestAccessLinkCommandValidator : AbstractValidator<RequestAccessLinkCommand>
{
    public RequestAccessLinkCommandValidator() => RuleFor(command => command.Identifier).NotEmpty().MaximumLength(UserAdministration.EmailMaxLength);
}

public sealed class CheckAccessLinkQueryValidator : AbstractValidator<CheckAccessLinkQuery>
{
    public CheckAccessLinkQueryValidator() => RuleFor(query => query.Token).NotEmpty().MaximumLength(AccessLinkService.TokenMaxLength);
}

public sealed class RedeemAccessLinkCommandValidator : AbstractValidator<RedeemAccessLinkCommand>
{
    public RedeemAccessLinkCommandValidator()
    {
        RuleFor(command => command.Token).NotEmpty().MaximumLength(AccessLinkService.TokenMaxLength);
        RuleFor(command => command.Password).StrongPassword();
    }
}

/// <summary>Starts and ends access links. The caller commits, together with its own change.</summary>
public sealed class AccessLinkService(IAccessLinkRepository links, IAccountDirectory accounts, AccessLinkChannel channel, MasterDataWriter writer)
{
    public const string Requested = "access.link.requested";
    public const string Used = "access.link.used";

    public const int TokenMaxLength = 100;

    /// <summary>Page of the web application. The token goes after <c>#</c>, which browsers never send to a server.</summary>
    public const string PagePath = "access";

    public const string FirstAccessTemplate = "access-first.v1";
    public const string PasswordResetTemplate = "access-reset.v1";

    public static readonly ApplicationError Unavailable = new(
        ProblemCodes.AccessLinkUnavailable, ErrorCategory.Unavailable, "This installation does not send access links by e-mail.", "SEC-011");

    public static readonly ApplicationError Invalid = new(
        ProblemCodes.AccessLinkInvalid, ErrorCategory.Gone, "The link was already used, replaced or has expired.", "SEC-011");

    public bool IsAvailable => channel.IsAvailable;

    /// <returns><c>false</c> when <paramref name="spaced"/> and the last request is too recent (SEC-012).</returns>
    public async Task<bool> RequestAsync(UserAccount user, bool spaced, CancellationToken cancellationToken)
    {
        if (await accounts.GetSecurityStampFingerprintAsync(user.UserId, cancellationToken) is not { } stamp)
            return false;
        var purpose = user.MustChangePassword ? AccessLinkPurpose.FirstAccess : AccessLinkPurpose.PasswordReset;
        var link = await links.FindAsync(user.UserId, cancellationToken);
        if (link is null)
            links.Add(link = AccessLink.Request(user.UserId, purpose, stamp, writer.UtcNow));
        else if (spaced && link.WasRequestedRecently(writer.UtcNow))
            return false;
        else
            link.Renew(purpose, stamp, writer.UtcNow);

        links.QueueMessage(link, purpose == AccessLinkPurpose.FirstAccess ? FirstAccessTemplate : PasswordResetTemplate);
        writer.Audit(Requested, UserAdministration.Resource, user.UserId, ruleIds: ["SEC-011"],
            details: new Dictionary<string, string> { ["purpose"] = purpose.ToString() });
        return true;
    }

    /// <summary>Ends the link of the user, if any: its address, password or access changed.</summary>
    public async Task CloseAsync(Guid userId, CancellationToken cancellationToken) =>
        (await links.FindAsync(userId, cancellationToken))?.Close(writer.UtcNow);
}

public sealed class AccessLinkHandlers(
    IAccessLinkRepository links,
    IAccessLinkTokens tokens,
    IAccountDirectory accounts,
    IUserAdministration users,
    ISessionRevocationService sessions,
    AccessLinkService service,
    MasterDataWriter writer) :
    IRequestHandler<RequestAccessLinkCommand, Result>,
    IRequestHandler<CheckAccessLinkQuery, Result<AccessLinkView>>,
    IRequestHandler<RedeemAccessLinkCommand, Result>
{
    /// <summary>Every answer to an anonymous request takes at least this long, so its duration does not reveal an account.</summary>
    public static readonly TimeSpan MinimumAnswerTime = TimeSpan.FromMilliseconds(400);

    public async Task<Result> Handle(RequestAccessLinkCommand request, CancellationToken cancellationToken)
    {
        if (!service.IsAvailable)
            return AccessLinkService.Unavailable;

        var started = Stopwatch.GetTimestamp();
        var queued = false;
        foreach (var user in await users.FindForRecoveryAsync(request.Identifier!.Trim(), cancellationToken))
        {
            if (user is { IsActive: true, Email.Length: > 0 })
                queued |= await service.RequestAsync(user, spaced: true, cancellationToken);
        }

        // A lost race means that another request of the same moment already sends the message.
        if (queued)
            await writer.CommitAsync(_ => Task.FromResult<long?>(null), _ => AccessLinkService.Invalid, cancellationToken);

        var remaining = MinimumAnswerTime - Stopwatch.GetElapsedTime(started);
        if (remaining > TimeSpan.Zero)
            await Task.Delay(remaining, cancellationToken);
        return Result.Success();
    }

    public async Task<Result<AccessLinkView>> Handle(CheckAccessLinkQuery request, CancellationToken cancellationToken) =>
        await FindUsableAsync(request.Token!, cancellationToken) is var (link, user)
            ? new AccessLinkView(user.UserName, link.Purpose.ToString(), link.ExpiresAtUtc!.Value)
            : AccessLinkService.Invalid;

    public async Task<Result> Handle(RedeemAccessLinkCommand request, CancellationToken cancellationToken)
    {
        // Same order as user administration: the audit commit is inside the Identity transaction (D35-1), and the lock
        // makes two uses of one link run one after the other.
        var result = await users.ExecuteAsync<Guid>(async token =>
        {
            if (await FindUsableAsync(request.Token!, token) is not var (_, user))
                return AccessLinkService.Invalid;
            if (await users.SetPasswordAsync(user.UserId, request.Password!, token) is { } error)
                return error;
            await sessions.RevokeAllAsync(user.UserId, SessionRevocationReason.PasswordChanged, token);
            await service.CloseAsync(user.UserId, token);
            writer.Audit(AccessLinkService.Used, UserAdministration.Resource, user.UserId, ruleIds: ["SEC-011"], actorId: user.UserId);
            return await writer.CommitAsync(_ => Task.FromResult<long?>(null), null, token) is null ? user.UserId : AccessLinkService.Invalid;
        }, cancellationToken);
        return result.IsSuccess ? Result.Success() : result.Error!;
    }

    private async Task<(AccessLink Link, UserAccount User)?> FindUsableAsync(string token, CancellationToken cancellationToken)
    {
        if (tokens.Hash(token) is not { } hash
            || await links.FindByTokenHashAsync(hash, cancellationToken) is not { } link
            || !link.IsUsable(await accounts.GetSecurityStampFingerprintAsync(link.UserId, cancellationToken), writer.UtcNow)
            || await users.FindAsync(link.UserId, cancellationToken) is not { IsActive: true } user)
            return null;
        return (link, user);
    }
}
