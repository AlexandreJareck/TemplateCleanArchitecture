using Shouldly;
using Template.Domain.Access;

namespace Template.Unit.Tests.DomainTests.Access;

public sealed class TwoStepSignInTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
    private static string[] Hashes(char seed = 'a') => [.. Enumerable.Range(0, TwoStepPolicy.RecoveryCodeCount).Select(index => $"{index}".PadRight(SessionFamily.HashLength, seed))];

    [Fact]
    public void AnUnfinishedSetup_AcceptsNoCode_AndCanStartAgain()
    {
        var item = TwoStepSignIn.Start(Guid.NewGuid(), "first", Now);
        item.IsEnabled.ShouldBeFalse();
        item.TryUseStep(10).ShouldBeFalse();
        item.TryUseRecoveryCode(Hashes()[0]).ShouldBeFalse();
        Should.Throw<InvalidOperationException>(() => item.ReplaceRecoveryCodes(Hashes()));

        item.Restart("second", Now.AddMinutes(1));
        (item.ProtectedKey, item.StartedAtUtc, item.Version).ShouldBe(("second", Now.AddMinutes(1), 2));
    }

    [Fact]
    public void ACode_IsAcceptedOnce_AndNeverAnOlderOne()
    {
        var item = Enabled();
        item.TryUseStep(10).ShouldBeFalse();
        item.TryUseStep(12).ShouldBeTrue();
        item.TryUseStep(12).ShouldBeFalse();
        item.TryUseStep(11).ShouldBeFalse();
        item.Version.ShouldBe(3);
        Should.Throw<InvalidOperationException>(() => item.Restart("other", Now));
        Should.Throw<InvalidOperationException>(() => item.Enable(20, Hashes(), Now));
    }

    [Fact]
    public void RecoveryCodes_AreUsedUp_AndReplaced()
    {
        var item = Enabled();
        item.TryUseRecoveryCode(Hashes()[4]).ShouldBeTrue();
        item.TryUseRecoveryCode(Hashes()[4]).ShouldBeFalse();
        item.RecoveryCodeHashes.Count.ShouldBe(9);
        item.ReplaceRecoveryCodes(Hashes('b'));
        item.TryUseRecoveryCode(Hashes()[5]).ShouldBeFalse();
        item.TryUseRecoveryCode(Hashes('b')[5]).ShouldBeTrue();
    }

    [Fact]
    public void WrongCodesInARow_Lock_AndAnAcceptedCodeClearsThem()
    {
        var item = Enabled();
        for (var attempt = 0; attempt < 4; attempt++)
            item.RecordFailure(Now);
        item.TryUseStep(11).ShouldBeTrue();
        item.FailedAttempts.ShouldBe(0);

        for (var attempt = 0; attempt < 5; attempt++)
            item.RecordFailure(Now);
        item.IsLocked(Now).ShouldBeTrue();
        item.IsLocked(Now + TwoStepPolicy.LockDuration).ShouldBeFalse();
        item.TryUseRecoveryCode(Hashes()[0]).ShouldBeTrue();
        item.LockedUntilUtc.ShouldBeNull();
    }

    [Fact]
    public void InvalidValues_AreRefused()
    {
        Should.Throw<ArgumentException>(() => TwoStepSignIn.Start(Guid.Empty, "key", Now));
        Should.Throw<ArgumentException>(() => TwoStepSignIn.Start(Guid.NewGuid(), "", Now));
        Should.Throw<ArgumentException>(() => TwoStepSignIn.Start(Guid.NewGuid(), "key", DateTime.SpecifyKind(Now, DateTimeKind.Local)));
        var item = TwoStepSignIn.Start(Guid.NewGuid(), "key", Now);
        Should.Throw<ArgumentException>(() => item.Enable(1, Hashes()[..9], Now));
        Should.Throw<ArgumentException>(() => item.Enable(1, Hashes().Select(hash => hash[1..]), Now));
    }

    private static TwoStepSignIn Enabled()
    {
        var item = TwoStepSignIn.Start(Guid.NewGuid(), "key", Now);
        item.Enable(10, Hashes(), Now);
        return item;
    }
}
