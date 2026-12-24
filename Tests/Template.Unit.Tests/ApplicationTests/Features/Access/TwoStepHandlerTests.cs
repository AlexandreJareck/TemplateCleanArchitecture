using Shouldly;
using Template.Application.Common.Results;
using Template.Application.Features.Access.TwoStep;
using Template.Application.Interfaces;
using Template.Application.Services.Access;
using Template.Application.Services.MasterData;
using Template.Domain.Access;

namespace Template.Unit.Tests.ApplicationTests.Features.Access;

/// <summary>Turning the second step on and off by the person (SEC-013..015) against port fakes.</summary>
public sealed class TwoStepHandlerTests
{
    private readonly AccessTestDoubles doubles = new();
    private Guid? actor;

    public TwoStepHandlerTests() => actor = doubles.Accounts.UserId;

    private MasterDataWriter Writer => new(doubles.UnitOfWork, doubles.Audit, doubles.Clock, new AccessTestDoubles.FixedRequestContext(), new Actor(actor?.ToString()));
    private TwoStepHandlers Handlers => new(doubles.TwoStep, doubles.TwoStepCodes, new TwoStepVerifier(doubles.TwoStepCodes, Writer), doubles.Accounts, Writer);

    [Fact]
    public async Task T_SEC_013_c_TheSetupNeedsThePassword_AndProtectsOnlyAfterACode()
    {
        (await Handlers.Handle(new StartTwoStepCommand("wrong"), default)).Error!.FieldErrors!.Keys.ShouldBe(["password"]);
        (await Handlers.Handle(new EnableTwoStepCommand("000001"), default)).Error!.Code.ShouldBe(ProblemCodes.InvalidTransition);
        doubles.TwoStep.Items.ShouldBeEmpty();

        var setup = (await Handlers.Handle(new StartTwoStepCommand("synthetic-password"), default)).Value;
        setup.ShouldBe(new TwoStepSetupView("MANUAL", "otpauth://synthetic-user", "M0 0h1v1h-1z", 1));
        (await Handlers.Handle(new StartTwoStepCommand("synthetic-password"), default)).IsSuccess.ShouldBeTrue();
        var item = doubles.TwoStep.Items.ShouldHaveSingleItem();
        item.ProtectedKey.ShouldBe("protected-2");
        (await Handlers.Handle(new GetTwoStepQuery(), default)).Value.ShouldBe(new TwoStepView(true, false, null, 0));
        doubles.Audit.Records.ShouldBeEmpty();

        var refused = (await Handlers.Handle(new EnableTwoStepCommand("999999"), default)).Error!;
        (refused.Code, refused.Category).ShouldBe((ProblemCodes.TwoStepCodeInvalid, Template.Application.Wrappers.ErrorCategory.BusinessRule));
        var codes = (await Handlers.Handle(new EnableTwoStepCommand("000 005"), default)).Value.RecoveryCodes;

        codes.Distinct().Count().ShouldBe(TwoStepPolicy.RecoveryCodeCount);
        item.RecoveryCodeHashes.ShouldNotContain(hash => codes.Contains(hash));
        item.LastUsedStep.ShouldBe(5);
        (await Handlers.Handle(new GetTwoStepQuery(), default)).Value.ShouldBe(new TwoStepView(true, true, AccessTestDoubles.Start, 10));
        doubles.Audit.Records.Select(record => record.Action).ShouldBe([TwoStepVerifier.Enabled]);
        (await Handlers.Handle(new StartTwoStepCommand("synthetic-password"), default)).Error!.Code.ShouldBe(ProblemCodes.InvalidTransition);
        (await Handlers.Handle(new EnableTwoStepCommand("000006"), default)).Error!.Code.ShouldBe(ProblemCodes.InvalidTransition);
    }

    [Fact]
    public async Task T_SEC_015_a_RecoveryCodes_WorkOnce_AndAreReplacedAgainstACode()
    {
        var item = doubles.TwoStep.AddEnabled(actor!.Value);

        var replaced = (await Handlers.Handle(new ReplaceRecoveryCodesCommand("recov-ery00"), default)).Value.RecoveryCodes;
        doubles.Audit.Records.Select(record => record.Action).ShouldBe([TwoStepVerifier.RecoveryCodeUsed, TwoStepVerifier.RecoveryCodesReplaced]);
        item.RecoveryCodeHashes.Count.ShouldBe(10);
        (await Handlers.Handle(new ReplaceRecoveryCodesCommand("recovery01"), default)).Error!.Code.ShouldBe(ProblemCodes.TwoStepCodeInvalid);

        (await Handlers.Handle(new DisableTwoStepCommand(replaced[3]), default)).IsSuccess.ShouldBeTrue();
        doubles.TwoStep.Items.ShouldBeEmpty();
        doubles.Audit.Records[^1].Action.ShouldBe(TwoStepVerifier.Disabled);
        (await Handlers.Handle(new DisableTwoStepCommand(replaced[4]), default)).Error!.Code.ShouldBe(ProblemCodes.InvalidTransition);
    }

    [Fact]
    public async Task T_SEC_014_b_FiveWrongCodes_CloseTheSecondStepForFifteenMinutes()
    {
        doubles.TwoStep.AddEnabled(actor!.Value);
        for (var attempt = 1; attempt < TwoStepPolicy.MaxFailedAttempts; attempt++)
            (await Handlers.Handle(new DisableTwoStepCommand("999999"), default)).Error!.Code.ShouldBe(ProblemCodes.TwoStepCodeInvalid);
        (await Handlers.Handle(new DisableTwoStepCommand("not-a-code"), default)).Error!.Code.ShouldBe(ProblemCodes.TwoStepLocked);

        (await Handlers.Handle(new DisableTwoStepCommand("000002"), default)).Error!.Code.ShouldBe(ProblemCodes.TwoStepLocked);
        doubles.Audit.Records.Count.ShouldBe(5);
        doubles.Clock.UtcNow += TwoStepPolicy.LockDuration;
        (await Handlers.Handle(new DisableTwoStepCommand("000002"), default)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task ALostRace_ChangesNothingForThisRequest()
    {
        doubles.TwoStep.AddEnabled(actor!.Value);
        doubles.UnitOfWork.ConflictsToThrow = 1;
        (await Handlers.Handle(new ReplaceRecoveryCodesCommand("000002"), default)).Error!.Code.ShouldBe(ProblemCodes.VersionMismatch);

        doubles.TwoStep.Items.Clear();
        doubles.UnitOfWork.ConflictsToThrow = 1;
        (await Handlers.Handle(new StartTwoStepCommand("synthetic-password"), default)).IsSuccess.ShouldBeFalse();
        doubles.UnitOfWork.ConflictsToThrow = 1;
        (await Handlers.Handle(new EnableTwoStepCommand("000002"), default)).IsSuccess.ShouldBeFalse();
    }

    [Fact]
    public async Task WithoutTheInstallationKey_NothingStarts()
    {
        doubles.TwoStepCodes.IsAvailable = false;
        (await Handlers.Handle(new GetTwoStepQuery(), default)).Value.IsAvailable.ShouldBeFalse();
        (await Handlers.Handle(new StartTwoStepCommand("synthetic-password"), default)).Error!.Code.ShouldBe(ProblemCodes.TwoStepUnavailable);
        (await Handlers.Handle(new EnableTwoStepCommand("000001"), default)).Error!.Code.ShouldBe(ProblemCodes.TwoStepUnavailable);
    }

    [Fact]
    public async Task WithoutAUser_EveryOperationIsRefused()
    {
        actor = null;
        string[] codes =
        [
            (await Handlers.Handle(new GetTwoStepQuery(), default)).Error!.Code, (await Handlers.Handle(new StartTwoStepCommand("p"), default)).Error!.Code,
            (await Handlers.Handle(new EnableTwoStepCommand("1"), default)).Error!.Code, (await Handlers.Handle(new ReplaceRecoveryCodesCommand("1"), default)).Error!.Code,
            (await Handlers.Handle(new DisableTwoStepCommand("1"), default)).Error!.Code
        ];
        codes.ShouldAllBe(code => code == ProblemCodes.SessionExpired);
    }

    [Fact]
    public void Validators_AndTextsWithoutSecrets()
    {
        new StartTwoStepCommandValidator().Validate(new StartTwoStepCommand("")).IsValid.ShouldBeFalse();
        new EnableTwoStepCommandValidator().Validate(new EnableTwoStepCommand(null)).IsValid.ShouldBeFalse();
        new ReplaceRecoveryCodesCommandValidator().Validate(new ReplaceRecoveryCodesCommand(new string('1', 41))).IsValid.ShouldBeFalse();
        new DisableTwoStepCommandValidator().Validate(new DisableTwoStepCommand("123 456")).IsValid.ShouldBeTrue();

        string[] texts =
        [
            new StartTwoStepCommand("SECRET").ToString(), new EnableTwoStepCommand("SECRET").ToString(), new ReplaceRecoveryCodesCommand("SECRET").ToString(),
            new DisableTwoStepCommand("SECRET").ToString(), new TwoStepSetupView("SECRET", "SECRET", "", 1).ToString(), new RecoveryCodesView(["SECRET"]).ToString(),
            new Template.Application.Interfaces.Access.TwoStepKey("SECRET", "SECRET", "SECRET", "", 1).ToString()
        ];
        texts.ShouldAllBe(text => !text.Contains("SECRET"));
    }

    private sealed record Actor(string? UserId) : IAuthenticatedUserService
    {
        public string? UserName => null;
    }
}
