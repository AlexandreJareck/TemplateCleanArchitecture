using System.IO.Compression;
using System.Text;
using Shouldly;
using Template.Application.Common.Results;
using Template.Application.Features.Files;
using Template.Application.Features.Requisitions;
using Template.Application.Interfaces.Files;
using Template.Application.Security;
using Template.Application.Services.Files;
using Template.Application.Wrappers;
using Template.Domain.Files;
using Template.Domain.Requisitions;
using Template.Unit.Tests.ApplicationTests.Features.Procurement;

namespace Template.Unit.Tests.ApplicationTests.Features.Files;

/// <summary>FIL-002..006 upload, attachment and download against port fakes; every byte is synthetic.</summary>
public sealed class FileUseCaseTests
{
    private const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    private readonly ProcurementTestDoubles doubles = new();
    private readonly Scanner scanner = new();

    [Fact]
    public async Task T_FIL_002_a_Upload_StoresVerifiedBytes_AndExpiresUntilAttached()
    {
        var draft = await DraftAsync();

        var file = (await UploadAsync(draft.Id, name: "..\\folder/offer.pdf")).Value;

        file.FileName.ShouldBe("offer.pdf");
        file.ExpiresAt.ShouldBe(ProcurementTestDoubles.Now.AddHours(24));
        doubles.Storage.Objects[file.Id].Length.ShouldBe((int)file.Length);
        doubles.Files.Items.Single().Status.ShouldBe(StoredFileStatus.Available);
        doubles.Audit.Records.ShouldContain(record => record.Action == "file.uploaded" && !record.Details.Values.Any(value => value.Contains("offer")));
        (await DownloadAsync(file.Id)).Error!.Code.ShouldBe(ProblemCodes.NotFound, "a loose upload is not readable");
    }

    [Fact]
    public async Task T_FIL_002_b_WrongContentTypeSizeOrOwner_IsRefusedBeforeAnyByteIsStored()
    {
        var draft = await DraftAsync();

        (await UploadAsync(draft.Id, "<html>"u8.ToArray())).Error!.Code.ShouldBe(ProblemCodes.FileTypeNotAllowed);
        (await UploadAsync(draft.Id, name: "offer.exe")).Error!.Code.ShouldBe(ProblemCodes.FileTypeNotAllowed);
        (await UploadAsync(draft.Id, mediaType: null)).Error.ShouldNotBeNull();
        (await UploadAsync(draft.Id, [])).Error!.FieldErrors!.Keys.ShouldBe(["file"]);
        (await UploadAsync(draft.Id, length: UploadPolicy.MaxBytes + 1)).Error!.Code.ShouldBe(ProblemCodes.FileTooLarge);
        (await UploadAsync(Guid.NewGuid())).Error!.Code.ShouldBe(ProblemCodes.NotFound);
        (await UploadAsync(draft.Id, ownerType: "receipt")).Error!.FieldErrors!.Keys.ShouldBe(["ownerType"]);
        (await UploadAsync(draft.Id, ownerType: "request-for-quotation")).Error!.Code.ShouldBe(ProblemCodes.NotFound);
        (await UploadAsync(draft.Id, ownerType: "purchase-order")).Error!.Code.ShouldBe(ProblemCodes.NotFound);

        var stranger = new ProcurementTestDoubles.Actor();
        doubles.Permissions.Grant(stranger.Id, SeededRoles.PermissionsByRole[SeededRoles.Requester]);
        doubles.ActAs(stranger);
        (await UploadAsync(draft.Id)).Error!.Code.ShouldBe(ProblemCodes.NotFound);
        doubles.ActAsSystem();
        (await UploadAsync(draft.Id)).Error!.Code.ShouldBe(ProblemCodes.Forbidden);

        doubles.Files.Items.ShouldBeEmpty();
        doubles.Storage.Objects.ShouldBeEmpty();
    }

    [Fact]
    public async Task T_FIL_002_c_AUserKeepsAtMostTwentyLooseUploads_AndExpiredOnesDoNotCount()
    {
        var draft = await DraftAsync();
        for (var index = 0; index < UploadPolicy.MaxUnattachedPerUser; index++)
            (await UploadAsync(draft.Id)).IsSuccess.ShouldBeTrue();

        (await UploadAsync(draft.Id)).Error!.Code.ShouldBe(ProblemCodes.FileLimitReached);

        doubles.Clock.UtcNow = ProcurementTestDoubles.Now.AddHours(24);
        (await UploadAsync(draft.Id)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task T_FIL_002_d_StorageFailures_LeaveAPendingRowForTheCleanup()
    {
        var draft = await DraftAsync();

        doubles.Storage.Unavailable = true;
        (await UploadAsync(draft.Id)).Error!.Code.ShouldBe(ProblemCodes.FileUnavailable);
        doubles.Storage.Unavailable = false;
        doubles.Storage.CorruptReads = true;
        (await UploadAsync(draft.Id)).Error!.Code.ShouldBe(ProblemCodes.FileUnavailable);

        doubles.Files.Items.Count.ShouldBe(2);
        doubles.Files.Items.ShouldAllBe(file => file.IsCleanupCandidate(FileRetentionPolicy.V1, ProcurementTestDoubles.Now.AddHours(24)));
    }

    [Fact]
    public async Task T_FIL_006_a_AnInfectedFile_IsDeletedAndRefused()
    {
        var draft = await DraftAsync();
        scanner.Verdict = MalwareScanVerdict.Infected;

        (await UploadAsync(draft.Id)).Error!.Code.ShouldBe(ProblemCodes.FileInfected);

        doubles.Storage.Objects.ShouldBeEmpty();
        doubles.Files.Items.Single().Status.ShouldBe(StoredFileStatus.Deleted);
        doubles.Audit.Records.ShouldContain(record => record.Action == "file.rejected");
    }

    [Fact]
    public async Task T_FIL_006_b_WithoutAVerdict_NothingIsAccepted_AndRetriesDoNotUseUpTheLimit()
    {
        var draft = await DraftAsync();
        scanner.Unavailable = true;
        for (var attempt = 0; attempt <= UploadPolicy.MaxUnattachedPerUser; attempt++)
        {
            var refusal = (await UploadAsync(draft.Id)).Error!;
            (refusal.Code, refusal.Category).ShouldBe((ProblemCodes.FileScanUnavailable, ErrorCategory.Unavailable));
        }

        doubles.Storage.Objects.ShouldBeEmpty();
        doubles.Files.Items.ShouldAllBe(file => file.Status == StoredFileStatus.Deleted);
        doubles.Audit.Records.ShouldNotContain(record => record.Action == "file.rejected");

        scanner.Unavailable = false;
        (await UploadAsync(draft.Id)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task T_FIL_006_c_WhenTheStorageFailsToo_TheInfectedFileStaysPendingForTheCleanup()
    {
        var draft = await DraftAsync();
        scanner.Verdict = MalwareScanVerdict.Infected;
        scanner.OnScan = () => doubles.Storage.Unavailable = true;

        (await UploadAsync(draft.Id)).Error!.Code.ShouldBe(ProblemCodes.FileInfected);

        doubles.Files.Items.Single().IsCleanupCandidate(FileRetentionPolicy.V1, ProcurementTestDoubles.Now.AddHours(24)).ShouldBeTrue();
        doubles.Audit.Records.ShouldContain(record => record.Action == "file.rejected");
    }

    [Fact]
    public async Task T_FIL_003_a_AnAttachedFile_FollowsTheReadPermissionOfItsRequisition()
    {
        var draft = await DraftAsync();
        var file = (await UploadAsync(draft.Id)).Value;

        var attached = (await AttachAsync(draft, file.Id)).Value.Attachments.Single();

        (attached.FileId, attached.FileName, attached.Length, attached.Status).ShouldBe((file.Id, "offer.pdf", file.Length, "Available"));
        var download = (await DownloadAsync(file.Id)).Value;
        (download.FileName, download.MediaType, download.Length).ShouldBe(("offer.pdf", "application/pdf", file.Length));
        await download.Content.DisposeAsync();
        (await AttachAsync(draft, file.Id)).Error!.FieldErrors!.Keys.ShouldBe(["fileId"], "a file is attached once");

        doubles.Storage.UnavailableOnRead = true;
        (await DownloadAsync(file.Id)).Error!.Code.ShouldBe(ProblemCodes.FileUnavailable);
        doubles.Storage.UnavailableOnRead = false;
        doubles.Storage.Objects.Clear();
        (await DownloadAsync(file.Id)).Error!.Code.ShouldBe(ProblemCodes.FileUnavailable);
        doubles.ActAs(new ProcurementTestDoubles.Actor());
        (await DownloadAsync(file.Id)).Error!.Code.ShouldBe(ProblemCodes.NotFound);
    }

    [Fact]
    public async Task T_FIL_002_e_OnlyTheUploadOfTheSameRecord_CanBeAttached()
    {
        var draft = await DraftAsync();
        var other = await DraftAsync();
        var foreign = (await UploadAsync(other.Id)).Value;

        (await AttachAsync(draft, foreign.Id)).Error!.FieldErrors!.Keys.ShouldBe(["fileId"]);
        (await AttachAsync(draft, Guid.NewGuid())).Error!.FieldErrors!.Keys.ShouldBe(["fileId"]);
        draft.Attachments.ShouldBeEmpty();
    }

    [Fact]
    public async Task T_FIL_004_d_RemovingADraftAttachment_OrDiscardingTheDraft_ExpiresTheFiles()
    {
        var draft = await DraftAsync();
        var first = (await UploadAsync(draft.Id)).Value;
        var second = (await UploadAsync(draft.Id)).Value;
        var attachment = (await AttachAsync(draft, first.Id)).Value.Attachments.Single();
        await AttachAsync(draft, second.Id);

        (await doubles.Drafts().Handle(new RemoveRequisitionAttachmentCommand(draft.Id, draft.Version, attachment.Id), default)).IsSuccess.ShouldBeTrue();
        (await DownloadAsync(first.Id)).Error!.Code.ShouldBe(ProblemCodes.NotFound);
        doubles.Files.Items.Single(file => file.Id == second.Id).ExpiresAtUtc.ShouldBeNull();

        (await doubles.Drafts().Handle(new DiscardRequisitionDraftCommand(draft.Id, draft.Version), default)).IsSuccess.ShouldBeTrue();
        doubles.Files.Items.ShouldAllBe(file => file.IsCleanupCandidate(FileRetentionPolicy.V1, ProcurementTestDoubles.Now));
    }

    [Fact]
    public async Task T_FIL_002_f_UploadContent_MustBeWhatItsTypeSays()
    {
        (await MatchesAsync("text/csv", Encoding.Latin1.GetBytes("descrição;preço\r\n"))).ShouldBeTrue();
        (await MatchesAsync("text/plain", "MZ\0\u0001"u8.ToArray())).ShouldBeFalse();
        (await MatchesAsync("text/plain", [(byte)'a', 0x1B])).ShouldBeFalse();
        (await MatchesAsync(Xlsx, Package("[Content_Types].xml", "xl/workbook.xml"))).ShouldBeTrue();
        (await MatchesAsync(Docx, Package("[Content_Types].xml", "word/document.xml"))).ShouldBeTrue();
        (await MatchesAsync(Docx, Package("[Content_Types].xml", "xl/workbook.xml"))).ShouldBeFalse();
        (await MatchesAsync(Xlsx, Package("[Content_Types].xml", "xl/workbook.xml", "xl/vbaProject.bin"))).ShouldBeFalse();
        (await MatchesAsync(Xlsx, Package("readme.txt"))).ShouldBeFalse();
        (await MatchesAsync(Xlsx, [0x50, 0x4B, 0x03, 0x04, 1, 2, 3, 4])).ShouldBeFalse();
    }

    private static Task<bool> MatchesAsync(string mediaType, byte[] content) =>
        FileContent.MatchesUploadAsync(new MemoryStream(content), mediaType, CancellationToken.None);

    private static byte[] Package(params string[] entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in entries)
                archive.CreateEntry(entry);
        }

        return buffer.ToArray();
    }

    private async Task<PurchaseRequisition> DraftAsync()
    {
        doubles.ActAs(doubles.Requester);
        var created = await doubles.Drafts().Handle(new CreateRequisitionDraftCommand(
            doubles.CostCenter.Id, "BRL", "Replacement laptops for the support team", ProcurementTestDoubles.Today.AddDays(10)), default);
        return doubles.Requisitions.Items.Single(item => item.Id == created.Value.Id);
    }

    private Task<Result<StoredFileView>> UploadAsync(
        Guid ownerId, byte[]? content = null, string name = "offer.pdf", string? mediaType = "application/pdf", string ownerType = "purchase-requisition", long? length = null)
    {
        content ??= "%PDF-1.7 synthetic"u8.ToArray();
        return doubles.FileHandlers(scanner).Handle(
            new UploadFileCommand(ownerType, ownerId, name, mediaType, new MemoryStream(content), length ?? content.Length), default);
    }

    private Task<Result<RequisitionView>> AttachAsync(PurchaseRequisition draft, Guid fileId) =>
        doubles.Drafts().Handle(new AddRequisitionAttachmentCommand(draft.Id, draft.Version, "renamed.exe", "text/html", 1, fileId), default);

    private Task<Result<FileDownload>> DownloadAsync(Guid id) => doubles.FileHandlers(scanner).Handle(new DownloadFileQuery(id), default);

    private sealed class Scanner : IMalwareScanner
    {
        public MalwareScanVerdict Verdict { get; set; } = MalwareScanVerdict.NotScanned;

        public bool Unavailable { get; set; }

        public Action OnScan { get; set; } = () => { };

        public Task<MalwareScanVerdict> ScanAsync(Guid fileId, string mediaType, CancellationToken cancellationToken)
        {
            OnScan();
            return Unavailable ? throw new MalwareScannerUnavailableException("synthetic") : Task.FromResult(Verdict);
        }
    }
}
