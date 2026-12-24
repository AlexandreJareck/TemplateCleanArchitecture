using Shouldly;
using Template.Domain.Files;

namespace Template.Unit.Tests.DomainTests.Files;

/// <summary>FIL-002/005: an upload becomes the attachment of one record, and a dropped attachment expires at once.</summary>
public sealed class AttachedFileTests
{
    private static readonly DateTime Now = new(2027, 3, 1, 13, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void T_FIL_002_g_Attach_ClearsTheExpiry_AndHappensOnce()
    {
        var file = Upload();
        var owner = Guid.NewGuid();

        file.Attach("receipt", owner, Now.AddHours(1)).ShouldBeNull();

        (file.OwnerType, file.OwnerId, file.AttachedAtUtc, file.ExpiresAtUtc).ShouldBe(("receipt", owner, Now.AddHours(1), null));
        file.IsDownloadable(Now.AddYears(1)).ShouldBeTrue();
        file.Attach("receipt", Guid.NewGuid(), Now.AddHours(2)).ShouldBe(FileErrors.NotAttachable);
        file.OwnerId.ShouldBe(owner);
    }

    [Fact]
    public void T_FIL_002_h_PendingOrExpiredUploads_AreNotAttachable()
    {
        StoredFile.CreatePending(Guid.NewGuid(), "receipt", Guid.NewGuid(), "a.pdf", "application/pdf", FileClassification.Internal, null, Now, Now.AddHours(24))
            .File!.Attach("receipt", Guid.NewGuid(), Now).ShouldBe(FileErrors.NotAttachable);
        Upload().Attach("receipt", Guid.NewGuid(), Now.AddHours(24)).ShouldBe(FileErrors.NotAttachable);
        Should.Throw<ArgumentException>(() => Upload().Attach("receipt", Guid.Empty, Now));
    }

    [Fact]
    public void T_FIL_005_e_Detach_ExpiresTheBytesNow_AndIgnoresLooseFiles()
    {
        var loose = Upload();
        loose.Detach(Now);
        loose.ExpiresAtUtc.ShouldBe(Now.AddHours(24));

        var file = Upload();
        file.Attach("purchase-requisition", Guid.NewGuid(), Now);
        file.Detach(Now.AddMinutes(5));

        file.IsDownloadable(Now.AddMinutes(5)).ShouldBeFalse();
        file.IsCleanupCandidate(FileRetentionPolicy.V1, Now.AddMinutes(5)).ShouldBeTrue();
    }

    [Theory]
    [InlineData("application/pdf", "offer.PDF", true)]
    [InlineData("image/jpeg", "photo.jpeg", true)]
    [InlineData("application/pdf", "offer.html", false)]
    [InlineData("text/html", "page.html", false)]
    [InlineData("text/plain", "run.exe", false)]
    [InlineData(null, "offer.pdf", false)]
    public void T_FIL_002_i_TheExtensionBelongsToTheMediaType(string? mediaType, string name, bool allowed) =>
        UploadPolicy.Allows(mediaType, name).ShouldBe(allowed);

    private static StoredFile Upload()
    {
        var file = StoredFile.CreatePending(
            Guid.NewGuid(), "purchase-order", Guid.NewGuid(), "a.pdf", "application/pdf", FileClassification.Internal, Guid.NewGuid(), Now, Now.AddHours(24)).File!;
        file.MarkAvailable(10, new string('a', 64), UploadPolicy.MaxBytes, Now).ShouldBeNull();
        return file;
    }
}
