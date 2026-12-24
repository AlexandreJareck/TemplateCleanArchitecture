using Shouldly;
using Template.Application.Common.Results;
using Template.Application.Features.Access.Links;
using Template.Application.Interfaces;
using Template.Application.Interfaces.Access;
using Template.Application.Services.Access;
using Template.Application.Services.MasterData;
using Template.Application.Wrappers;
using Template.Domain.Access;

namespace Template.Unit.Tests.ApplicationTests.Features.Access;

/// <summary>SEC-011 and SEC-012 against port fakes.</summary>
public sealed class AccessLinkHandlerTests
{
    private const string Password = "Synthetic#1";
    private readonly AccessTestDoubles doubles = new();
    private readonly UserAdministrationHandlerTests.FakeUsers users = new();
    private readonly Guid user;
    private bool emails = true;

    public AccessLinkHandlerTests()
    {
        user = users.Add();
        users.Change(user, account => account with { UserName = "ana", Email = "ana@example.invalid" });
    }

    private AccessLinkHandlers Handlers
    {
        get
        {
            var writer = new MasterDataWriter(doubles.UnitOfWork, doubles.Audit, doubles.Clock, new AccessTestDoubles.FixedRequestContext(), new Anonymous());
            return new AccessLinkHandlers(doubles.AccessLinks, doubles.AccessLinkTokens, doubles.Accounts, users,
                new SessionRevocationService(doubles.Sessions, doubles.UnitOfWork, doubles.Recorder, doubles.Clock),
                new AccessLinkService(doubles.AccessLinks, doubles.Accounts, new AccessLinkChannel(emails), writer), writer);
        }
    }

    [Fact]
    public async Task T_SEC_012_a_TheAnswerIsTheSame_WhetherOrNotTheAccountExists()
    {
        users.Change(users.Add(), account => account with { UserName = "without.address" });
        var blocked = users.Add();
        users.Change(blocked, account => account with { UserName = "blocked", Email = "blocked@example.invalid", IsActive = false });

        foreach (var identifier in new[] { "nobody", "without.address", "blocked", " ana@example.invalid ", "ana" })
            (await Handlers.Handle(new RequestAccessLinkCommand(identifier), default)).IsSuccess.ShouldBeTrue();

        // The second request of the same person came too soon.
        doubles.AccessLinks.Messages.ShouldHaveSingleItem().UserId.ShouldBe(user);
        doubles.Audit.Records.ShouldHaveSingleItem().ActorId.ShouldBeNull();
        doubles.Clock.UtcNow += AccessLinkPolicy.RequestInterval;
        await Handlers.Handle(new RequestAccessLinkCommand("ana"), default);
        doubles.AccessLinks.Messages.Count.ShouldBe(2);

        emails = false;
        (await Handlers.Handle(new RequestAccessLinkCommand("ana"), default)).Error!.Code.ShouldBe(ProblemCodes.AccessLinkUnavailable);
    }

    [Fact]
    public async Task T_SEC_012_d_AnUnknownAccount_TakesAsLongAsAKnownOne()
    {
        foreach (var identifier in new[] { "nobody", "ana" })
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await Handlers.Handle(new RequestAccessLinkCommand(identifier), default);
            watch.Elapsed.ShouldBeGreaterThan(AccessLinkHandlers.MinimumAnswerTime - TimeSpan.FromMilliseconds(20));
        }
    }

    [Fact]
    public async Task ALostRace_IsNotShown()
    {
        doubles.UnitOfWork.ConflictsToThrow = 1;
        (await Handlers.Handle(new RequestAccessLinkCommand("ana"), default)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task T_SEC_011_c_ALinkSetsThePasswordOnce_AndEndsEverySession()
    {
        var token = Issue();
        doubles.AddFamily(user, AccessTestDoubles.Sha('a'));

        var view = (await Handlers.Handle(new CheckAccessLinkQuery(token), default)).Value;
        (view.UserName, view.Purpose).ShouldBe(("ana", "PasswordReset"));
        (await Handlers.Handle(new RedeemAccessLinkCommand(token, Password), default)).IsSuccess.ShouldBeTrue();

        users.Password.ShouldBe(Password);
        doubles.Sessions.Families.Single().RevocationReason.ShouldBe(SessionRevocationReason.PasswordChanged);
        (doubles.Audit.Records[^1].Action, doubles.Audit.Records[^1].ActorId).ShouldBe(("access.link.used", user));
        (await Handlers.Handle(new RedeemAccessLinkCommand(token, "Synthetic#2"), default)).Error!.Code.ShouldBe(ProblemCodes.AccessLinkInvalid);
        (await Handlers.Handle(new CheckAccessLinkQuery(token), default)).Error!.Code.ShouldBe(ProblemCodes.AccessLinkInvalid);
        users.Password.ShouldBe(Password);
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("stamp")]
    [InlineData("blocked")]
    [InlineData("unknown")]
    public async Task AnUnusableLink_ChangesNothing(string why)
    {
        var token = Issue();
        switch (why)
        {
            case "expired": doubles.Clock.UtcNow += AccessLinkPolicy.PasswordResetLifetime; break;
            case "stamp": doubles.Accounts.CurrentFingerprint = AccessTestDoubles.Sha('z'); break;
            case "blocked": users.Block(user); break;
            default: token = doubles.AccessLinkTokens.Create().Token; break;
        }

        (await Handlers.Handle(new RedeemAccessLinkCommand(token, Password), default)).Error!.Code.ShouldBe(ProblemCodes.AccessLinkInvalid);
        users.Password.ShouldBeNull();
    }

    [Fact]
    public async Task ARefusedPassword_KeepsTheLink()
    {
        var token = Issue();
        users.NextError = ApplicationError.Validation("password", "The new password must differ from the temporary one.");
        (await Handlers.Handle(new RedeemAccessLinkCommand(token, Password), default)).Error!.FieldErrors!.Keys.ShouldBe(["password"]);
        users.NextError = null;
        (await Handlers.Handle(new RedeemAccessLinkCommand(token, Password), default)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void Requests_AreValidated_AndNeverPrintTheirContent()
    {
        new RequestAccessLinkCommandValidator().Validate(new RequestAccessLinkCommand(" ")).IsValid.ShouldBeFalse();
        new CheckAccessLinkQueryValidator().Validate(new CheckAccessLinkQuery(new string('a', 101))).IsValid.ShouldBeFalse();
        new RedeemAccessLinkCommandValidator().Validate(new RedeemAccessLinkCommand("token", "weak")).IsValid.ShouldBeFalse();
        new RedeemAccessLinkCommandValidator().Validate(new RedeemAccessLinkCommand("token", Password)).IsValid.ShouldBeTrue();
        string[] texts = [new RequestAccessLinkCommand("secret").ToString(), new CheckAccessLinkQuery("secret").ToString(), new RedeemAccessLinkCommand("secret", "secret").ToString()];
        texts.ShouldAllBe(text => !text.Contains("secret"));
    }

    private string Issue()
    {
        var link = AccessLink.Request(user, AccessLinkPurpose.PasswordReset, AccessTestDoubles.FakeAccounts.Fingerprint, doubles.Clock.UtcNow);
        var (token, hash) = doubles.AccessLinkTokens.Create();
        link.Issue(hash, doubles.Clock.UtcNow);
        doubles.AccessLinks.Add(link);
        return token;
    }

    private sealed class Anonymous : IAuthenticatedUserService
    {
        public string? UserId => null;
        public string? UserName => null;
    }
}
