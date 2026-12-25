#nullable enable
namespace Template.Application.Common.Results;

/// <summary>
/// Stable Problem Details <c>code</c> values (docs/product/api-guidelines.md §5). Clients branch on status and code
/// only; never rename a published value.
/// </summary>
public static class ProblemCodes
{
    public const string Validation = "validation";
    public const string NotFound = "not-found";
    public const string InvalidTransition = "invalid-transition";

    public const string InvalidCredentials = "auth.invalid-credentials";
    public const string SessionExpired = "auth.session-expired";
    public const string SessionRevoked = "auth.session-revoked";
    public const string RefreshInProgress = "auth.refresh-in-progress";
    public const string CsrfInvalid = "auth.csrf-invalid";
    public const string Forbidden = "auth.forbidden";
    public const string RateLimited = "auth.rate-limited";
    public const string AccessLinkInvalid = "auth.access-link-invalid";
    public const string AccessLinkUnavailable = "auth.access-link-unavailable";

    // Two-step sign-in (SEC-013..016).
    public const string TwoStepRequired = "auth.two-step-required";
    public const string TwoStepCodeInvalid = "auth.two-step-code-invalid";
    public const string TwoStepLocked = "auth.two-step-locked";
    public const string TwoStepUnavailable = "auth.two-step-unavailable";

    public const string VersionMismatch = "concurrency.version-mismatch";
    public const string PreconditionRequired = "concurrency.precondition-required";

    public const string IdempotencyKeyRequired = "idempotency.key-required";
    public const string IdempotencyKeyReused = "idempotency.key-reused";
    public const string IdempotencyInProgress = "idempotency.in-progress";

    // Phase 25: master data (ORG-*, SUP-*, CAT-*) and optional enrichment (INT-001).
    public const string ReasonRequired = "reason-required";
    public const string OrganizationCodeDuplicate = "organization.code-duplicate";
    public const string OrganizationInactive = "organization.inactive";
    public const string DepartmentHasActiveCostCenters = "organization.department-has-active-cost-centers";
    public const string OrganizationSettingsLocked = "organization.settings-locked";
    public const string SupplierTaxIdInvalid = "supplier.tax-id-invalid";
    public const string SupplierTaxIdDuplicate = "supplier.tax-id-duplicate";
    public const string SupplierActivationIncomplete = "supplier.activation-incomplete";
    public const string SupplierNotEligible = "supplier.not-eligible";
    public const string CatalogCodeDuplicate = "catalog.code-duplicate";
    public const string CatalogInactive = "catalog.inactive";
    public const string ProviderUnavailable = "integration.provider-unavailable";
    public const string ProviderRejected = "integration.provider-rejected";

    // Phase 27: budgeting (BUD-*), requisitions (REQ-*) and attachment metadata (FIL-002/004).
    public const string BudgetPeriodOverlap = "budget.period-overlap";
    public const string BudgetPeriodCodeDuplicate = "budget.period-code-duplicate";
    public const string BudgetPeriodClosed = "budget.period-closed";
    public const string BudgetPeriodHasOpenReservations = "budget.period-has-open-reservations";
    public const string BudgetAllocationDuplicate = "budget.allocation-duplicate";
    public const string BudgetAllocationHasOpenReservations = "budget.allocation-has-open-reservations";
    public const string BudgetBelowReserved = "budget.below-reserved";
    public const string BudgetNoOpenAllocation = "budget.no-open-allocation";
    public const string BudgetInsufficient = "budget.insufficient";
    public const string BudgetReservationExists = "budget.reservation-exists";
    public const string RequisitionNotSubmittable = "requisition.not-submittable";
    public const string RequisitionImmutable = "requisition.immutable";
    public const string FileTooLarge = "file.too-large";
    public const string FileTypeNotAllowed = "file.type-not-allowed";
    public const string FileInfected = "file.infected";
    public const string FileScanUnavailable = "file.scan-unavailable";
    public const string FileLimitReached = "file.limit-reached";
    public const string FileImmutable = "file.immutable";

    // Phase 29: sourcing (SRC-*), waivers and BUD-009.
    public const string RfqRequisitionNotEligible = "rfq.requisition-not-eligible";
    public const string RfqAlreadyActive = "rfq.already-active";
    public const string RfqDeadlineInvalid = "rfq.deadline-invalid";
    public const string RfqInsufficientInvitations = "rfq.insufficient-invitations";
    public const string RfqDeadlinePassed = "rfq.deadline-passed";
    public const string RfqSupplierAlreadyInvited = "rfq.supplier-already-invited";
    public const string RfqDirectSingleSupplier = "rfq.direct-single-supplier";
    public const string RfqNoPendingSuppliers = "rfq.no-pending-suppliers";
    public const string RfqRateNotNeeded = "rfq.rate-not-needed";
    public const string WaiverRequired = "waiver.required";
    public const string WaiverPermissionRequired = "waiver.permission-required";
    public const string QuoteLate = "quote.late";
    public const string QuoteSupplierNotInvited = "quote.supplier-not-invited";
    public const string QuoteImmutable = "quote.immutable";
    public const string QuoteExists = "quote.exists";
    public const string QuoteExpired = "quote.expired";
    public const string AwardNotEligible = "award.not-eligible";
    public const string AwardPendingExists = "award.pending-exists";
    public const string AwardInsufficientQuotations = "award.insufficient-quotations";
    public const string AwardNonLeadingRequiresWaiver = "award.non-leading-requires-waiver";
    public const string AwardComparisonIncomplete = "award.comparison-incomplete";

    // Phase 30: files and reports (FIL-*, RPT-*).
    public const string ReportTypeUnknown = "report.type-unknown";
    public const string ReportSourceNotAvailable = "report.source-not-available";
    public const string ReportNotReady = "report.not-ready";
    public const string ReportExpired = "report.expired";
    public const string FileUnavailable = "file.unavailable";

    // Phase 31: approval workflow (APR-*, POL-001).
    public const string ApprovalNotAssignee = "approval.not-assignee";
    public const string ApprovalStepNotCurrent = "approval.step-not-current";
    public const string ApprovalSelfApproval = "approval.self-approval";
    public const string ApprovalDuplicateApprover = "approval.duplicate-approver";
    public const string ApprovalMakerChecker = "approval.maker-checker";
    public const string ApprovalInvalidDelegate = "approval.invalid-delegate";
    public const string ApprovalStepAlreadyDecided = "approval.step-already-decided";
    public const string ApprovalInstanceEnded = "approval.instance-ended";
    public const string ApprovalWorkflowUnavailable = "approval.workflow-unavailable";
    public const string PolicyVersionInUse = "policy.version-in-use";

    // Phase 32: purchase orders and receiving (PUR-*, RCV-*).
    public const string PurchaseOrderImmutable = "purchase-order.immutable";
    public const string PurchaseOrderNotIssuable = "purchase-order.not-issuable";
    public const string PurchaseOrderHasReceipts = "purchase-order.has-receipts";
    public const string PurchaseOrderDocumentNotReady = "purchase-order.document-not-ready";
    public const string PurchaseOrderNotRetryable = "purchase-order.not-retryable";
    public const string ReceiptOrderNotReceivable = "receipt.order-not-receivable";
    public const string ReceiptOverReceipt = "receipt.over-receipt";
    public const string ReceiptImmutable = "receipt.immutable";
    public const string ReceiptCorrectionOutOfRange = "receipt.correction-out-of-range";

    // User administration (USR-*).
    public const string UserNameDuplicate = "user.name-duplicate";
    public const string UserSelfAdministration = "user.self-administration";
    public const string UserLastAdministrator = "user.last-administrator";
}
