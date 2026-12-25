using Shouldly;
using Template.Application.Common.Results;
using Template.Application.Features.Access.Links;
using Template.Application.Features.Access.Users;
using Template.Application.Interfaces;
using Template.Application.Interfaces.Access;
using Template.Application.Security;
using Template.Application.Services.Access;
using Template.Application.Services.MasterData;
using Template.Domain.Access;

namespace Template.Unit.Tests.ApplicationTests.Features.Access;

/// <summary>User administration rules USR-001..006 against port fakes.</summary>
public sealed class UserAdministrationHandlerTests
{
    private const string Reason = "Left the company today.";
    private readonly AccessTestDoubles doubles = new();
    private readonly FakeUsers users = new();
    private readonly Guid actor;

    public UserAdministrationHandlerTests() => actor = users.Add(SeededRoles.Administrator);

    private bool emails = true;

    private MasterDataWriter Writer => new(doubles.UnitOfWork, doubles.Audit, doubles.Clock, new AccessTestDoubles.FixedRequestContext(), new Actor(actor));

    private UserCommandHandlers Handlers => new(
        users,
        new SessionRevocationService(doubles.Sessions, doubles.UnitOfWork, doubles.Recorder, doubles.Clock),
        new AccessLinkService(doubles.AccessLinks, doubles.Accounts, new AccessLinkChannel(emails), Writer),
        doubles.TwoStep,
        Writer);

    [Fact]
    public async Task T_USR_007_a_WithoutATemporaryPassword_TheUserReceivesALink()
    {
        var created = await Handlers.Handle(new CreateUserCommand("ana", "Ana", "ana@example.invalid", null, []), default);

        created.Value.MustChangePassword.ShouldBeTrue();
        doubles.AccessLinks.Messages.ShouldHaveSingleItem().ShouldBe(
            (created.Value.UserId, doubles.AccessLinks.Links.Single().RequestId, AccessLinkService.FirstAccessTemplate));
        doubles.Audit.Records.Select(record => record.Action).ShouldBe(["access.user.created", "access.link.requested"]);
        doubles.Audit.Records[1].Details.ShouldBe(new Dictionary<string, string> { ["purpose"] = "FirstAccess" });

        emails = false;
        (await Handlers.Handle(new CreateUserCommand("eva", "Eva", "eva@example.invalid", null, []), default)).Error!.Code.ShouldBe(ProblemCodes.AccessLinkUnavailable);
        (await Handlers.Handle(new CreateUserCommand("eva", "Eva", null, "Synthetic#1", []), default)).IsSuccess.ShouldBeTrue();
        doubles.AccessLinks.Messages.Count.ShouldBe(1);
    }

    [Fact]
    public async Task T_USR_007_b_AnAdministratorSendsTheLink_OnlyToAnActiveOtherUserWithAnAddress()
    {
        var user = users.Add(SeededRoles.Buyer);
        (await Handlers.Handle(new SendAccessLinkCommand(user), default)).Error!.FieldErrors!.Keys.ShouldBe(["email"]);
        users.Change(user, account => account with { Email = "ana@example.invalid" });
        (await Handlers.Handle(new SendAccessLinkCommand(user), default)).IsSuccess.ShouldBeTrue();
        (await Handlers.Handle(new SendAccessLinkCommand(user), default)).IsSuccess.ShouldBeTrue();
        doubles.AccessLinks.Links.Count.ShouldBe(1);
        doubles.AccessLinks.Messages.Select(message => message.Template).ShouldBe([AccessLinkService.PasswordResetTemplate, AccessLinkService.PasswordResetTemplate]);
        doubles.AccessLinks.Messages[0].RequestId.ShouldNotBe(doubles.AccessLinks.Links[0].RequestId);

        users.Block(user);
        (await Handlers.Handle(new SendAccessLinkCommand(user), default)).Error!.Code.ShouldBe(ProblemCodes.InvalidTransition);
        (await Handlers.Handle(new SendAccessLinkCommand(actor), default)).Error!.Code.ShouldBe(ProblemCodes.UserSelfAdministration);
        (await Handlers.Handle(new SendAccessLinkCommand(Guid.NewGuid()), default)).Error!.Code.ShouldBe(ProblemCodes.NotFound);
        emails = false;
        (await Handlers.Handle(new SendAccessLinkCommand(user), default)).Error!.Code.ShouldBe(ProblemCodes.AccessLinkUnavailable);
    }

    [Theory]
    [InlineData("email", true)]
    [InlineData("name", false)]
    [InlineData("block", true)]
    [InlineData("reset", true)]
    public async Task T_SEC_011_d_AChangedAccount_WithdrawsTheLink(string change, bool withdrawn)
    {
        var user = users.Add(SeededRoles.Buyer);
        doubles.AccessLinks.Add(AccessLink.Request(user, AccessLinkPurpose.PasswordReset, AccessTestDoubles.FakeAccounts.Fingerprint, doubles.Clock.UtcNow));

        var result = change switch
        {
            "email" => await Handlers.Handle(new UpdateUserCommand(user, 1, "Person", "new@example.invalid"), default),
            "name" => await Handlers.Handle(new UpdateUserCommand(user, 1, "Renamed", null), default),
            "block" => await Handlers.Handle(new DeactivateUserCommand(user, 1, Reason), default),
            _ => await Handlers.Handle(new ResetUserPasswordCommand(user, 1, "Synthetic#1"), default)
        };

        result.IsSuccess.ShouldBeTrue();
        (doubles.AccessLinks.Links.Single().ClosedAtUtc is not null).ShouldBe(withdrawn);
    }

    [Fact]
    public async Task T_USR_001_a_Create_TrimsAndAudits_WithoutPersonalData()
    {
        var result = await Handlers.Handle(new CreateUserCommand(" ana.lima ", " Ana Lima ", " ", "Synthetic#1", [SeededRoles.Buyer, SeededRoles.Buyer]), default);

        result.Value.UserName.ShouldBe("ana.lima");
        result.Value.DisplayName.ShouldBe("Ana Lima");
        result.Value.Email.ShouldBeNull();
        result.Value.Roles.ShouldBe([SeededRoles.Buyer]);
        result.Value.MustChangePassword.ShouldBeTrue();
        var record = doubles.Audit.Records.ShouldHaveSingleItem();
        record.Action.ShouldBe("access.user.created");
        record.ActorId.ShouldBe(actor);
        record.Details.ShouldBe(new Dictionary<string, string> { ["roles"] = SeededRoles.Buyer });
    }

    [Fact]
    public async Task T_USR_001_b_Create_RefusesDuplicateName_AndUnknownRole()
    {
        users.NextError = UserAdministration.UserNameDuplicate;
        (await Handlers.Handle(new CreateUserCommand("ana", "Ana", null, "Synthetic#1", []), default)).Error!.Code.ShouldBe(ProblemCodes.UserNameDuplicate);
        (await Handlers.Handle(new CreateUserCommand("ana", "Ana", null, "Synthetic#1", ["Wizard"]), default)).Error!.FieldErrors!.Keys.ShouldBe(["roles"]);
        doubles.Audit.Records.ShouldBeEmpty();
        doubles.UnitOfWork.Saves.ShouldBe(0);
    }

    [Fact]
    public async Task Update_AuditsOnlyFieldNames_AndIgnoresNoChange_AlsoForTheActor()
    {
        var updated = await Handlers.Handle(new UpdateUserCommand(actor, 1, "New Name", "new@example.invalid"), default);
        updated.Value.DisplayName.ShouldBe("New Name");
        doubles.Audit.Records.Single().Details["fields"].ShouldBe("displayName,email");

        var same = await Handlers.Handle(new UpdateUserCommand(actor, 2, " New Name ", "new@example.invalid"), default);
        same.Value.Version.ShouldBe("2");
        doubles.Audit.Records.Count.ShouldBe(1);
    }

    [Fact]
    public async Task T_USR_003_a_RolesAreReplaced_AndTheDifferenceIsAudited()
    {
        var user = users.Add(SeededRoles.Buyer, SeededRoles.Receiver);

        var result = await Handlers.Handle(new ChangeUserRolesCommand(user, 1, [SeededRoles.Receiver, SeededRoles.Auditor]), default);

        result.Value.Roles.ShouldBe([SeededRoles.Auditor, SeededRoles.Receiver]);
        doubles.Audit.Records.Single().Details.ShouldBe(new Dictionary<string, string> { ["addedRoles"] = SeededRoles.Auditor, ["removedRoles"] = SeededRoles.Buyer });
        (await Handlers.Handle(new ChangeUserRolesCommand(user, 2, [SeededRoles.Receiver, SeededRoles.Auditor]), default)).IsSuccess.ShouldBeTrue();
        doubles.Audit.Records.Count.ShouldBe(1);
        (await Handlers.Handle(new ChangeUserRolesCommand(user, 2, ["Wizard"]), default)).Error!.Code.ShouldBe(ProblemCodes.Validation);
    }

    [Fact]
    public async Task T_USR_004_a_AnAdministratorNeverChangesTheirOwnAccess()
    {
        users.Add(SeededRoles.Administrator);
        var results = new[]
        {
            await Handlers.Handle(new ChangeUserRolesCommand(actor, 1, [SeededRoles.ProcurementManager]), default),
            await Handlers.Handle(new DeactivateUserCommand(actor, 1, Reason), default),
            await Handlers.Handle(new ReactivateUserCommand(actor, 1, null), default),
            await Handlers.Handle(new ResetUserPasswordCommand(actor, 1, "Synthetic#1"), default)
        };

        results.ShouldAllBe(result => result.Error!.Code == ProblemCodes.UserSelfAdministration);
        users.Writes.ShouldBe(0);
    }

    [Fact]
    public async Task T_USR_005_a_TheLastActiveAdministratorStays()
    {
        // The actor was blocked by a concurrent change after the request was authorized.
        var last = users.Add(SeededRoles.Administrator);
        users.Block(actor);

        (await Handlers.Handle(new DeactivateUserCommand(last, 1, Reason), default)).Error!.Code.ShouldBe(ProblemCodes.UserLastAdministrator);
        (await Handlers.Handle(new ChangeUserRolesCommand(last, 1, [SeededRoles.Buyer]), default)).Error!.Code.ShouldBe(ProblemCodes.UserLastAdministrator);
        (await Handlers.Handle(new ChangeUserRolesCommand(last, 1, [SeededRoles.Administrator, SeededRoles.Auditor]), default)).IsSuccess.ShouldBeTrue();
        (await Handlers.Handle(new DeactivateUserCommand(users.Add(SeededRoles.Buyer), 1, Reason), default)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task T_USR_006_a_Blocking_NeedsReason_EndsSessions_AndNamesTheAdministrator()
    {
        var user = users.Add(SeededRoles.Buyer);
        doubles.AddFamily(user, AccessTestDoubles.Sha('a'));

        (await Handlers.Handle(new DeactivateUserCommand(user, 1, "short"), default)).Error!.Code.ShouldBe(ProblemCodes.ReasonRequired);
        var blocked = await Handlers.Handle(new DeactivateUserCommand(user, 1, Reason), default);

        blocked.Value.IsActive.ShouldBeFalse();
        doubles.Sessions.Families.Single().RevocationReason.ShouldBe(SessionRevocationReason.AccountDeactivated);
        doubles.Audit.Records.Select(record => (record.Action, record.ActorId, record.Reason)).ShouldBe(
            [("security.session.revoked", actor, "account-deactivated"), ("access.user.deactivated", actor, Reason)]);

        (await Handlers.Handle(new DeactivateUserCommand(user, 2, Reason), default)).Error!.Extensions!["currentState"].ShouldBe("Inactive");
        (await Handlers.Handle(new ReactivateUserCommand(user, 2, null), default)).Value.IsActive.ShouldBeTrue();
        (await Handlers.Handle(new ReactivateUserCommand(user, 3, null), default)).Error!.Code.ShouldBe(ProblemCodes.InvalidTransition);
    }

    [Fact]
    public async Task T_USR_002_a_Reset_GivesATemporaryPassword_AndEndsSessions()
    {
        var user = users.Add(SeededRoles.Buyer);
        doubles.AddFamily(user, AccessTestDoubles.Sha('a'));

        (await Handlers.Handle(new ResetUserPasswordCommand(user, 1, "Synthetic#1"), default)).Value.MustChangePassword.ShouldBeTrue();

        doubles.Sessions.Families.Single().RevocationReason.ShouldBe(SessionRevocationReason.PasswordReset);
        doubles.Audit.Records[^1].Action.ShouldBe("access.user.password-reset");
        doubles.Audit.Records[^1].Details.ShouldBeEmpty();
    }

    [Fact]
    public async Task T_USR_008_a_AnAdministratorRemovesTheSecondStep_AndEndsTheSessions()
    {
        var user = users.Add(SeededRoles.Buyer);
        doubles.TwoStep.AddEnabled(user);
        doubles.AddFamily(user, AccessTestDoubles.Sha('f'));
        (await Handlers.Handle(new UpdateUserCommand(user, 1, "Person", null), default)).Value.TwoStepEnabled.ShouldBeTrue();

        (await Handlers.Handle(new RemoveTwoStepCommand(user, 1, "short"), default)).Error!.Code.ShouldBe(ProblemCodes.ReasonRequired);
        (await Handlers.Handle(new RemoveTwoStepCommand(user, 9, Reason), default)).Error!.Code.ShouldBe(ProblemCodes.VersionMismatch);
        (await Handlers.Handle(new RemoveTwoStepCommand(actor, 1, Reason), default)).Error!.Code.ShouldBe(ProblemCodes.UserSelfAdministration);
        doubles.TwoStep.Items.Count.ShouldBe(1);

        (await Handlers.Handle(new RemoveTwoStepCommand(user, 1, Reason), default)).Value.TwoStepEnabled.ShouldBeFalse();
        doubles.TwoStep.Items.ShouldBeEmpty();
        doubles.Sessions.Families.Single().RevocationReason.ShouldBe(SessionRevocationReason.TwoStepRemoved);
        doubles.Audit.Records.Select(record => record.Action).ShouldBe([SecurityAuditActions.SessionRevoked, TwoStepVerifier.Removed]);
        doubles.Audit.Records.ShouldAllBe(record => record.ActorId == actor);
        doubles.Audit.Records[0].Reason.ShouldBe("two-step-removed");
        doubles.Audit.Records[1].Reason.ShouldBe(Reason);

        (await Handlers.Handle(new RemoveTwoStepCommand(user, 1, Reason), default)).Error!.Code.ShouldBe(ProblemCodes.InvalidTransition);
    }

    [Fact]
    public async Task Changes_NeedAnExistingUser_AndTheCurrentVersion()
    {
        var user = users.Add();
        (await Handlers.Handle(new UpdateUserCommand(Guid.NewGuid(), 1, "Name", null), default)).Error!.Code.ShouldBe(ProblemCodes.NotFound);
        (await Handlers.Handle(new UpdateUserCommand(user, null, "Name", null), default)).Error!.Code.ShouldBe(ProblemCodes.PreconditionRequired);
        (await Handlers.Handle(new UpdateUserCommand(user, 9, "Name", null), default)).Error!.Code.ShouldBe(ProblemCodes.VersionMismatch);
    }

    [Fact]
    public async Task StoreFailures_AreReturned_AndNothingIsAudited()
    {
        var user = users.Add(SeededRoles.Buyer);
        var blocked = users.Add();
        users.Block(blocked);
        users.NextError = UserAdministration.NotFound;

        (await Handlers.Handle(new UpdateUserCommand(user, 1, "Name", null), default)).IsSuccess.ShouldBeFalse();
        (await Handlers.Handle(new ChangeUserRolesCommand(user, 1, []), default)).IsSuccess.ShouldBeFalse();
        (await Handlers.Handle(new DeactivateUserCommand(user, 1, Reason), default)).IsSuccess.ShouldBeFalse();
        (await Handlers.Handle(new ReactivateUserCommand(blocked, 1, null), default)).IsSuccess.ShouldBeFalse();
        (await Handlers.Handle(new ResetUserPasswordCommand(user, 1, "Synthetic#1"), default)).IsSuccess.ShouldBeFalse();
        doubles.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task Queries_ReturnTheUserAndTheRoles()
    {
        var queries = new UserQueryHandlers(users, doubles.TwoStep);
        (await queries.Handle(new GetUserQuery(actor), default)).Value.Roles.ShouldBe([SeededRoles.Administrator]);
        (await queries.Handle(new GetUserQuery(Guid.NewGuid()), default)).Error!.Code.ShouldBe(ProblemCodes.NotFound);
        (await queries.Handle(new ListRolesQuery(), default)).Value.Count.ShouldBe(SeededRoles.All.Count);
    }

    [Fact]
    public void Validators_AndCommandsThatCarryAPassword()
    {
        CreateUserCommand Create(string? name = "ana", string? display = "Ana", string? email = null, string? password = "Synthetic#1") => new(name, display, email, password, null);
        var create = new CreateUserCommandValidator();
        create.Validate(Create(email: "ana@example.invalid")).IsValid.ShouldBeTrue();
        create.Validate(Create(email: "ana@example.invalid", password: null)).IsValid.ShouldBeTrue();
        foreach (var invalid in new[] { Create(name: "ab"), Create(display: " "), Create(email: "not-an-email"), Create(password: "weak"), Create(password: null) })
            create.Validate(invalid).IsValid.ShouldBeFalse();
        new UpdateUserCommandValidator().Validate(new UpdateUserCommand(actor, 1, null, null)).IsValid.ShouldBeFalse();
        new ChangeUserRolesCommandValidator().Validate(new ChangeUserRolesCommand(actor, 1, null)).IsValid.ShouldBeFalse();
        new ResetUserPasswordCommandValidator().Validate(new ResetUserPasswordCommand(actor, 1, "Synthetic1")).IsValid.ShouldBeFalse();

        string[] texts = [Create().ToString(), new ResetUserPasswordCommand(actor, 1, "Synthetic#1").ToString(), new NewUserAccount("a", "A", null, "Synthetic#1", []).ToString()];
        texts.ShouldAllBe(text => !text.Contains("Synthetic#1"));
    }

    internal sealed record Actor(Guid Id) : IAuthenticatedUserService
    {
        public string? UserId => Id.ToString();
        public string? UserName => "synthetic-admin";
    }

    internal sealed class FakeUsers : IUserAdministration
    {
        private readonly Dictionary<Guid, UserAccount> accounts = [];
        public ApplicationError? NextError { get; set; }
        public int Writes { get; private set; }

        public Guid Add(params string[] roles)
        {
            var id = Guid.NewGuid();
            accounts[id] = new UserAccount(id, $"user-{id:N}", "Person", null, true, false, roles, AccessTestDoubles.Start, 1);
            return id;
        }

        public string? Password { get; private set; }

        public void Change(Guid id, Func<UserAccount, UserAccount> change) => accounts[id] = change(accounts[id]);

        public Task<IReadOnlyList<UserAccount>> FindForRecoveryAsync(string identifier, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<UserAccount>>([.. accounts.Values.Where(user => user.UserName == identifier || user.Email == identifier)]);

        public Task<ApplicationError?> SetPasswordAsync(Guid userId, string password, CancellationToken cancellationToken)
        {
            if (NextError is null)
                Password = password;
            return Write(userId, user => user with { MustChangePassword = false });
        }

        public void Block(Guid id) => accounts[id] = accounts[id] with { IsActive = false };

        public Task<UserAccount?> FindAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult(accounts.GetValueOrDefault(userId));

        public Task<IReadOnlyList<RoleSummary>> ListRolesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RoleSummary>>(SeededRoles.All.Select(role => new RoleSummary(role, SeededRoles.PermissionsByRole[role])).ToArray());

        public Task<Result<T>> ExecuteAsync<T>(Func<CancellationToken, Task<Result<T>>> change, CancellationToken cancellationToken) => change(cancellationToken);

        public Task<bool> AnyOtherActiveAdministratorAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(accounts.Values.Any(user => user.UserId != userId && user.IsActive && user.Roles.Contains(SeededRoles.Administrator)));

        public Task<Result<Guid>> CreateAsync(NewUserAccount account, CancellationToken cancellationToken)
        {
            if (NextError is { } error)
                return Task.FromResult<Result<Guid>>(error);
            var id = Add([.. account.Roles]);
            accounts[id] = accounts[id] with { UserName = account.UserName, DisplayName = account.DisplayName, Email = account.Email, MustChangePassword = true };
            return Task.FromResult<Result<Guid>>(id);
        }

        public Task<ApplicationError?> UpdateProfileAsync(Guid userId, string displayName, string? email, CancellationToken cancellationToken) =>
            Write(userId, user => user with { DisplayName = displayName, Email = email });

        public Task<ApplicationError?> SetRolesAsync(Guid userId, IReadOnlyList<string> roles, CancellationToken cancellationToken) =>
            Write(userId, user => user with { Roles = roles });

        public Task<ApplicationError?> SetActiveAsync(Guid userId, bool active, CancellationToken cancellationToken) =>
            Write(userId, user => user with { IsActive = active });

        public Task<ApplicationError?> ResetPasswordAsync(Guid userId, string temporaryPassword, CancellationToken cancellationToken) =>
            Write(userId, user => user with { MustChangePassword = true });

        private Task<ApplicationError?> Write(Guid id, Func<UserAccount, UserAccount> change)
        {
            if (NextError is null)
            {
                Writes++;
                accounts[id] = change(accounts[id]) with { Version = accounts[id].Version + 1 };
            }

            return Task.FromResult(NextError);
        }
    }
}
