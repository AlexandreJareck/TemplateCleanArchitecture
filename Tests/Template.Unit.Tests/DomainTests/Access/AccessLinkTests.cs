using Shouldly;
using Template.Domain.Access;

namespace Template.Unit.Tests.DomainTests.Access;

public sealed class AccessLinkTests
{
    private static readonly DateTime Now = new(2027, 3, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly string Stamp = new('a', SessionFamily.HashLength);
    private static readonly string Hash = new('b', SessionFamily.HashLength);

    [Theory]
    [InlineData(AccessLinkPurpose.FirstAccess, 3 * 24 * 60)]
    [InlineData(AccessLinkPurpose.PasswordReset, 30)]
    public void T_SEC_011_a_ALinkWorksFromItsMessageUntilItExpires(AccessLinkPurpose purpose, int minutes)
    {
        var link = AccessLink.Request(Guid.NewGuid(), purpose, Stamp, Now);
        link.IsUsable(Stamp, Now).ShouldBeFalse();

        var sent = Now.AddMinutes(10);
        link.Issue(Hash, sent);

        link.IsUsable(Stamp, sent.AddMinutes(minutes).AddTicks(-1)).ShouldBeTrue();
        link.IsUsable(Stamp, sent.AddMinutes(minutes)).ShouldBeFalse();
        link.IsUsable(Hash, sent).ShouldBeFalse();
        link.IsUsable(null, sent).ShouldBeFalse();
    }

    [Fact]
    public void T_SEC_011_b_AUsedOrReplacedLink_StopsWorking()
    {
        var link = AccessLink.Request(Guid.NewGuid(), AccessLinkPurpose.PasswordReset, Stamp, Now);
        var first = link.RequestId;
        link.Issue(Hash, Now);
        link.Renew(AccessLinkPurpose.FirstAccess, Stamp, Now);
        link.IsUsable(Stamp, Now).ShouldBeFalse();
        link.IsAwaited(first, Now).ShouldBeFalse();
        link.IsAwaited(link.RequestId, Now).ShouldBeTrue();
        link.IsAwaited(link.RequestId, Now.AddDays(3)).ShouldBeFalse();

        link.Issue(Hash, Now);
        link.Close(Now);
        var version = link.Version;
        link.Close(Now.AddDays(1));
        (link.Version, link.ClosedAtUtc, link.TokenHash).ShouldBe((version, Now, null));
        link.IsUsable(Stamp, Now).ShouldBeFalse();
        Should.Throw<InvalidOperationException>(() => link.Issue(Hash, Now));
    }

    [Fact]
    public void T_SEC_012_b_RequestsAreSpaced_ButNotAfterTheLinkWasUsed()
    {
        var link = AccessLink.Request(Guid.NewGuid(), AccessLinkPurpose.PasswordReset, Stamp, Now);
        link.WasRequestedRecently(Now.AddMinutes(5).AddTicks(-1)).ShouldBeTrue();
        link.WasRequestedRecently(Now.AddMinutes(5)).ShouldBeFalse();
        link.Close(Now);
        link.WasRequestedRecently(Now).ShouldBeFalse();
    }

    [Fact]
    public void InvalidInput_IsRefused()
    {
        Should.Throw<ArgumentException>(() => AccessLink.Request(Guid.Empty, AccessLinkPurpose.FirstAccess, Stamp, Now));
        Should.Throw<ArgumentException>(() => AccessLink.Request(Guid.NewGuid(), AccessLinkPurpose.FirstAccess, "short", Now));
        Should.Throw<ArgumentException>(() => AccessLink.Request(Guid.NewGuid(), AccessLinkPurpose.FirstAccess, Stamp, DateTime.SpecifyKind(Now, DateTimeKind.Local)));
        Should.Throw<ArgumentException>(() => AccessLink.Request(Guid.NewGuid(), AccessLinkPurpose.FirstAccess, Stamp, Now).Issue("short", Now));
    }
}
