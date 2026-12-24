#nullable enable
using System.Text.RegularExpressions;
using FluentValidation;
using MediatR;
using Template.Application.Common.Concurrency;
using Template.Application.Common.Results;
using Template.Application.Helpers;
using Template.Application.Interfaces.Access;
using Template.Application.Wrappers;
using Template.Domain.Common;

namespace Template.Application.Features.Access.Users;

public sealed record UserView(
    Guid UserId,
    string UserName,
    string? DisplayName,
    string? Email,
    bool IsActive,
    bool MustChangePassword,
    IReadOnlyList<string> Roles,
    DateTime CreatedAt,
    string Version,
    bool TwoStepEnabled)
{
    public static UserView From(UserAccount account, bool twoStepEnabled) => new(
        account.UserId, account.UserName, account.DisplayName, account.Email, account.IsActive, account.MustChangePassword,
        account.Roles, account.CreatedAtUtc, VersionPrecondition.Format(account.Version), twoStepEnabled);
}

public sealed record GetUserQuery(Guid Id) : IRequest<Result<UserView>>;

public sealed record ListRolesQuery : IRequest<Result<IReadOnlyList<RoleSummary>>>;

/// <summary>USR-001/002/007: an active user with a temporary password or, without one, with an access link sent by e-mail.</summary>
public sealed record CreateUserCommand(string? UserName, string? DisplayName, string? Email, string? TemporaryPassword, IReadOnlyList<string>? Roles)
    : IRequest<Result<UserView>>
{
    public override string ToString() => nameof(CreateUserCommand);
}

/// <summary>Display name and email; the user name is immutable here (USR-001).</summary>
public sealed record UpdateUserCommand(Guid Id, long? ExpectedVersion, string? DisplayName, string? Email) : IRequest<Result<UserView>>;

/// <summary>USR-003: replaces the whole set of roles.</summary>
public sealed record ChangeUserRolesCommand(Guid Id, long? ExpectedVersion, IReadOnlyList<string>? Roles) : IRequest<Result<UserView>>;

/// <summary>USR-006: blocks sign-in and ends every session; reason required.</summary>
public sealed record DeactivateUserCommand(Guid Id, long? ExpectedVersion, string? Reason) : IRequest<Result<UserView>>;

public sealed record ReactivateUserCommand(Guid Id, long? ExpectedVersion, string? Reason) : IRequest<Result<UserView>>;

/// <summary>USR-007: sends a link with which the user chooses a password; the current password keeps working until then.</summary>
public sealed record SendAccessLinkCommand(Guid Id) : IRequest<Result<UserView>>;

/// <summary>USR-008: turns off the second step of a person who lost the phone and the recovery codes; ends every session.</summary>
public sealed record RemoveTwoStepCommand(Guid Id, long? ExpectedVersion, string? Reason) : IRequest<Result<UserView>>;

/// <summary>USR-002: a new temporary password; ends every session of the user.</summary>
public sealed record ResetUserPasswordCommand(Guid Id, long? ExpectedVersion, string? TemporaryPassword) : IRequest<Result<UserView>>
{
    public override string ToString() => nameof(ResetUserPasswordCommand);
}

public static class UserAdministration
{
    public const int UserNameMinLength = 3;
    public const int UserNameMaxLength = 100;
    public const int EmailMaxLength = 256;

    public const string Resource = "user";
    public const string Created = "access.user.created";
    public const string Updated = "access.user.updated";
    public const string RolesChanged = "access.user.roles-changed";
    public const string Deactivated = "access.user.deactivated";
    public const string Reactivated = "access.user.reactivated";
    public const string PasswordReset = "access.user.password-reset";

    public static readonly ApplicationError NotFound = new(ProblemCodes.NotFound, ErrorCategory.NotFound, "The user was not found.");

    public static readonly ApplicationError UserNameDuplicate = new(
        ProblemCodes.UserNameDuplicate, ErrorCategory.Conflict, "Another user already has this user name.", "USR-001");

    public static readonly ApplicationError SelfAdministration = new(
        ProblemCodes.UserSelfAdministration, ErrorCategory.Forbidden,
        "Administrators cannot change their own roles, block themselves or reset their own password here.", "USR-004");

    public static readonly ApplicationError LastAdministrator = new(
        ProblemCodes.UserLastAdministrator, ErrorCategory.BusinessRule, "At least one active user must be able to manage users.", "USR-005");

    public static readonly ApplicationError ReasonRequired = new(
        ProblemCodes.ReasonRequired, ErrorCategory.Validation, "A reason of 10 to 500 characters is required.", "USR-006");

    public static ApplicationError InvalidTransition(string currentState) => new(
        ProblemCodes.InvalidTransition, ErrorCategory.Conflict, "The user is already in this state.", "USR-006",
        new Dictionary<string, object?> { ["currentState"] = currentState });

    internal static IRuleBuilderOptions<T, string?> StrongPassword<T>(this IRuleBuilder<T, string?> rule) =>
        rule.NotEmpty()
            .MaximumLength(Commands.CreateSessionCommand.PasswordMaxLength)
            .Must(password => password is null || Regex.IsMatch(password, Regexs.Password))
            .WithMessage("The password needs at least 8 characters with upper case, lower case, a digit and one of #$^+=!*()@%&.");

    internal static void Profile<T>(AbstractValidator<T> validator, System.Linq.Expressions.Expression<Func<T, string?>> displayName, System.Linq.Expressions.Expression<Func<T, string?>> email)
    {
        validator.RuleFor(displayName).NotEmpty().MaximumLength(MasterDataRules.NameMaxLength);
        validator.RuleFor(email).MaximumLength(EmailMaxLength).EmailAddress();
    }
}

public sealed class CreateUserCommandValidator : AbstractValidator<CreateUserCommand>
{
    public CreateUserCommandValidator()
    {
        RuleFor(command => command.UserName).NotEmpty().Length(UserAdministration.UserNameMinLength, UserAdministration.UserNameMaxLength);
        UserAdministration.Profile(this, command => command.DisplayName, command => command.Email);
        RuleFor(command => command.TemporaryPassword).StrongPassword().When(command => command.TemporaryPassword is not null);
        RuleFor(command => command.Email).NotEmpty().When(command => command.TemporaryPassword is null)
            .WithMessage("An e-mail address is required to send the access link.");
    }
}

public sealed class UpdateUserCommandValidator : AbstractValidator<UpdateUserCommand>
{
    public UpdateUserCommandValidator() => UserAdministration.Profile(this, command => command.DisplayName, command => command.Email);
}

public sealed class ChangeUserRolesCommandValidator : AbstractValidator<ChangeUserRolesCommand>
{
    public ChangeUserRolesCommandValidator() => RuleFor(command => command.Roles).NotNull();
}

public sealed class ResetUserPasswordCommandValidator : AbstractValidator<ResetUserPasswordCommand>
{
    public ResetUserPasswordCommandValidator() => RuleFor(command => command.TemporaryPassword).StrongPassword();
}
