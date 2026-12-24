import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import type { ApplicationError } from '@application/common/application-error';
import type { FileOwner, StoredFile } from '@application/files/files';
import type { SupplierSummary } from '@application/master-data/master-data';
import { RequisitionUseCases } from '@application/procurement/procurement';
import { PurchasingUseCases } from '@application/purchasing/purchasing';
import {
  SourcingUseCases,
  type ComparisonEntry,
  type QuoteInput,
  type QuoteRevision,
  type QuoteSource,
  type Rfq,
  type RfqAction,
  type RfqAward,
  type RfqHistoryEntry,
  type SupplierDelivery,
  type RfqStep,
  type RfqSupplier,
} from '@application/sourcing/sourcing';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { NgIcon, provideIcons } from '@ng-icons/core';
import { lucideBell, lucideCheck } from '@ng-icons/lucide';
import { HlmButton } from '@presentation/shared-ui/button';
import { HlmInput } from '@presentation/shared-ui/input';
import { ActionConfirmation, type ActionConfirmationRequest } from '../shared/action-confirmation';
import { daysBetween, localDayOf } from '../../domain/date-display';
import { Attachments } from '../shared/attachments';
import { FormDrawer } from '../shared/form-drawer';
import { MoneyPipe, ProblemFeedback, StatusBadge } from '../shared/procurement-ui';
import { OrganizationContext } from '../state/organization.context';
import { SessionFacade } from '../state/session.facade';
import { MASTER_DATA_PORT, SOURCING_PORT } from '../state/ports';
import { HlmNativeSelectImports } from '@presentation/shared-ui/native-select';
import { HlmTableImports } from '@presentation/shared-ui/table';
import {
  LocalDatePipe,
  InstantPipe,
  ActorName,
  CodeLabelPipe,
  PolicyVersionPipe,
  TaxIdLabelPipe,
} from '../shared/display';

type Pending = 'cancel' | 'close-early' | 'withdraw-quote' | 'award' | 'extend' | undefined;

interface QuoteForm {
  supplierId: string;
  quoteId: string;
  currency: string;
  lines: { rfqLineNumber: number; quantityOffered: string; unitPrice: string }[];
  freight: string;
  discount: string;
  taxesIncluded: string;
  validUntil: string;
  deliveryDays: string;
  paymentTerms: string;
  notes: string;
  source: QuoteSource;
  receivedAt: string;
  files: readonly StoredFile[];
}

const SOURCES: readonly QuoteSource[] = ['Email', 'Phone', 'Document', 'Other'];

/**
 * Guided RFQ workspace (SRC-001..022): five steps that follow the server status, with the action of the current step
 * first and forms in a drawer. It covers requisition snapshot lines, invitations with supplier snapshots, publication with the
 * deadline and the Direct waiver reason, buyer-entered quote revisions, close, the server comparison (raw and
 * normalized totals, rate provenance, coverage, validity reasons, rank, warnings), manual rate, recommendation and
 * award confirmation with the waiver reasons the server asks for, history and conflict recovery. The browser formats
 * and previews only; ranks, conversions and totals come from the API.
 */
@Component({
  selector: 'app-rfq-detail-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    CodeLabelPipe,
    PolicyVersionPipe,
    TaxIdLabelPipe,
    LocalDatePipe,
    InstantPipe,
    ActorName,
    ...HlmTableImports,
    ...HlmNativeSelectImports,
    RouterLink,
    TranslocoPipe,
    HlmButton,
    HlmInput,
    ActionConfirmation,
    MoneyPipe,
    ProblemFeedback,
    Attachments,
    StatusBadge,
    NgIcon,
    FormDrawer,
  ],
  providers: [provideIcons({ lucideBell, lucideCheck })],
  templateUrl: './rfq-detail.page.html',
  styleUrls: ['./data-pages.css', './detail-pages.css', './rfq-detail.page.css'],
})
export class RfqDetailPage {
  private readonly port = inject(SOURCING_PORT);
  private readonly masterData = inject(MASTER_DATA_PORT);
  private readonly transloco = inject(TranslocoService);
  private readonly route = inject(ActivatedRoute);
  private readonly organization = inject(OrganizationContext);
  readonly sources = SOURCES;
  protected readonly session = inject(SessionFacade);
  readonly rfq = signal<Rfq | undefined>(undefined);
  readonly history = signal<readonly RfqHistoryEntry[]>([]);
  readonly suppliers = signal<readonly SupplierSummary[]>([]);
  readonly error = signal<ApplicationError | undefined>(undefined);
  readonly notice = signal<string | undefined>(undefined);
  readonly pending = signal<Pending>(undefined);
  readonly inviteSupplier = signal('');
  readonly deadline = signal('');
  readonly waiverReason = signal('');
  readonly reason = signal('');
  readonly quoteForm = signal<QuoteForm | undefined>(undefined);
  readonly uploading = signal(false);
  readonly owner = computed<FileOwner | undefined>(() => {
    const rfq = this.rfq();
    return rfq && { type: 'request-for-quotation', id: rfq.id };
  });
  readonly withdrawQuoteId = signal('');
  readonly awardEntry = signal<ComparisonEntry | undefined>(undefined);
  readonly justification = signal('');
  readonly insufficientReason = signal('');
  readonly nonLeadingReason = signal('');
  readonly waiverNeeded = signal<readonly ('insufficient' | 'non-leading')[]>([]);
  readonly rateCurrency = signal('');
  readonly rateValue = signal('');
  readonly rateDate = signal('');
  readonly entries = computed(() => SourcingUseCases.rankedEntries(this.rfq()?.comparison));
  readonly pendingSuppliers = computed(() => SourcingUseCases.supplierWithoutQuote(this.rfq()));
  readonly steps = computed(() => {
    const rfq = this.rfq();
    return rfq ? SourcingUseCases.steps(rfq) : [];
  });
  readonly supplierRows = computed(() => SourcingUseCases.suppliers(this.rfq()));
  readonly activeCount = computed(() => SourcingUseCases.activeInvitations(this.rfq()).length);
  readonly receivedCount = computed(
    () => this.supplierRows().filter((row) => row.state === 'received').length,
  );
  private readonly withoutAnyQuote = computed(
    () =>
      new Set(SourcingUseCases.supplierWithoutAnyQuote(this.rfq()).map((item) => item.supplierId)),
  );
  readonly deliveries = signal<readonly SupplierDelivery[]>([]);
  /** Newest e-mail of each supplier; nothing for a delivery that was only recorded because e-mails are off. */
  private readonly emails = computed(
    () =>
      new Map(
        this.deliveries()
          .filter((delivery) => delivery.status !== 'Recorded')
          .map((delivery) => [delivery.supplierId, delivery]),
      ),
  );
  /** Supplier whose quote revisions are expanded. */
  readonly openSupplier = signal('');
  /** Calendar days to the deadline in the organization time zone; `undefined` once it has passed. */
  readonly daysLeft = computed(() => {
    const deadline = Date.parse(this.rfq()?.deadline ?? '');
    const now = this.loadedAt();
    if (Number.isNaN(deadline) || deadline <= now) return undefined;
    const zone = this.organization.timeZone();
    return daysBetween(localDayOf(now, zone), localDayOf(deadline, zone));
  });
  private readonly loadedAt = signal(Date.now());
  readonly quoteTitle = computed(() => {
    const form = this.quoteForm();
    if (!form) return '';
    const name = this.supplierRows().find((row) => row.invitation.supplierId === form.supplierId)
      ?.invitation.supplierLegalName;
    const action = this.transloco.translate(
      form.quoteId ? 'sourcing.reviseQuote' : 'sourcing.enterQuote',
    );
    return `${action}: ${name ?? ''}`;
  });
  /** The page feedback moves into the drawer while one is open, where the user is looking. */
  readonly drawerOpen = computed(
    () => !!this.quoteForm() || this.pending() === 'extend' || this.pending() === 'award',
  );
  readonly eligibleSuppliers = computed(() => {
    const invited = new Set(
      SourcingUseCases.activeInvitations(this.rfq()).map((invitation) => invitation.supplierId),
    );
    return this.suppliers().filter((supplier) => supplier.eligible && !invited.has(supplier.id));
  });
  readonly quotePreview = computed(
    () =>
      RequisitionUseCases.preview(
        (this.quoteForm()?.lines ?? []).map((line) => ({
          quantity: line.quantityOffered,
          unitPrice: line.unitPrice,
        })),
      ).total,
  );
  readonly confirmation = computed<ActionConfirmationRequest | undefined>(() => {
    switch (this.pending()) {
      case 'cancel':
        return {
          title: this.transloco.translate('sourcing.confirmCancel'),
          actionLabel: this.transloco.translate('sourcing.cancel'),
        };
      case 'close-early':
        return {
          title: this.transloco.translate('sourcing.confirmCloseEarly'),
          actionLabel: this.transloco.translate('sourcing.closeEarly'),
          description: this.transloco.translate('sourcing.closeEarlyHelp'),
        };
      case 'withdraw-quote':
        return {
          title: this.transloco.translate('sourcing.confirmWithdrawQuote'),
          actionLabel: this.transloco.translate('sourcing.withdrawQuote'),
        };
      default:
        return undefined;
    }
  });

  constructor() {
    this.route.paramMap.subscribe(() => void this.load());
  }

  /** The awarded total in the base or requisition currency, only when it adds information. */
  protected converted(award: RfqAward) {
    const currency = award.awardedTotal?.currency;
    return [award.normalizedTotal, award.requisitionCurrencyTotal].find(
      (total) => total && total.currency !== currency,
    );
  }

  emailOf(supplierId: string) {
    return this.emails().get(supplierId);
  }

  emailFailureKey(delivery: SupplierDelivery) {
    return PurchasingUseCases.notificationFailureKey(delivery.failureCode);
  }

  can(action: RfqAction) {
    return SourcingUseCases.can(this.rfq(), action);
  }

  async load() {
    const id = this.route.snapshot.paramMap.get('id') ?? '';
    const [rfq, history, deliveries] = await Promise.all([
      this.port.get(id),
      this.port.history(id),
      this.port.deliveries(id),
    ]);
    if (!rfq.ok) {
      this.error.set(rfq.error);
      return;
    }
    this.error.set(undefined);
    this.loadedAt.set(Date.now());
    this.apply(rfq.value);
    this.history.set(history.ok ? history.value : []);
    this.deliveries.set(deliveries.ok ? deliveries.value : []);
    if (rfq.value.allowedActions.includes('invite') && this.suppliers().length === 0) {
      const suppliers = await this.masterData.listSuppliers({
        page: 1,
        pageSize: 100,
        sort: 'legalName',
      });
      if (suppliers.ok) this.suppliers.set(suppliers.value.items);
    }
  }

  async invite() {
    const supplierId = this.inviteSupplier();
    await this.run((rfq) => this.port.invite(rfq, supplierId), 'sourcing.invited');
    // Clear only the choice that was invited: the user may already have picked the next supplier meanwhile.
    if (this.inviteSupplier() === supplierId) this.inviteSupplier.set('');
  }

  removeInvitation(supplierId: string) {
    return this.run((rfq) => this.port.removeInvitation(rfq, supplierId), 'sourcing.removedNotice');
  }

  publish() {
    const deadline = SourcingUseCases.deadlineInstant(this.deadline());
    if (!deadline) return;
    return this.run(
      (rfq) => this.port.publish(rfq, deadline, this.waiverReason()),
      'sourcing.published',
    );
  }

  askExtend() {
    this.deadline.set('');
    this.reason.set('');
    this.openDrawer('extend');
  }

  async extend() {
    const deadline = SourcingUseCases.deadlineInstant(this.deadline());
    if (!deadline) return;
    const done = await this.run(
      (rfq) => this.port.extendDeadline(rfq, deadline, this.reason()),
      'sourcing.extended',
    );
    if (done) this.pending.set(undefined);
  }

  remind() {
    return this.run((rfq) => this.port.remind(rfq), 'sourcing.reminded');
  }

  close() {
    return this.run((rfq) => this.port.close(rfq), 'sourcing.closedNotice');
  }

  /** SRC-009: only a supplier without any quote gets a first one; otherwise the change is a revision. */
  canEnterQuote(row: RfqSupplier) {
    return this.can('enter-quote') && this.withoutAnyQuote().has(row.invitation.supplierId);
  }

  openQuote(supplierId: string, quoteId = '') {
    this.error.set(undefined);
    this.notice.set(undefined);
    this.resetQuote(quoteId, supplierId);
  }

  closeDrawer() {
    this.quoteForm.set(undefined);
    this.pending.set(undefined);
    this.error.set(undefined);
  }

  toggleQuote(supplierId: string) {
    this.openSupplier.update((current) => (current === supplierId ? '' : supplierId));
  }

  stepDetail(step: RfqStep, rfq: Rfq): string {
    const say = (key: string, params: Record<string, unknown> = {}) =>
      this.transloco.translate<string>(`sourcing.steps.${key}`, params);
    switch (step) {
      case 'prepare':
        return say(rfq.lines.length === 1 ? 'itemsOne' : 'items', { count: rfq.lines.length });
      case 'invite':
        return say('invited', { count: this.activeCount(), required: rfq.requiredInvitations });
      case 'quotes':
        if (rfq.status === 'Draft') return say('afterPublishing');
        return rfq.commercialDetailsVisible
          ? say('received', { count: this.receivedCount(), total: this.activeCount() })
          : say('restricted');
      case 'compare':
        return rfq.comparison
          ? say('valid', { count: rfq.comparison.validQuoteCount })
          : say('afterClosing');
      case 'submit':
        return rfq.status === 'AwardPending' || rfq.status === 'Awarded'
          ? this.transloco.translate(`statuses.${rfq.status}`)
          : say('toApproval');
    }
  }

  /** What the supplier section asks for now, in the words of the current step. */
  supplierHeading(rfq: Rfq): string {
    const say = (key: string, params: Record<string, unknown> = {}) =>
      this.transloco.translate<string>(`sourcing.${key}`, params);
    if (rfq.status === 'Draft') return say('inviteHeading');
    if (rfq.status !== 'Published' || !rfq.commercialDetailsVisible) return say('invitations');
    const missing = this.pendingSuppliers().length;
    if (missing === 0) return say('allReceived');
    return missing === 1 ? say('missingOne') : say('missingMany', { count: missing });
  }

  askWithdraw(quoteId: string) {
    this.withdrawQuoteId.set(quoteId);
    this.pending.set('withdraw-quote');
  }

  patch(change: Partial<QuoteForm>) {
    this.quoteForm.update((form) => (form ? { ...form, ...change } : form));
  }

  patchLine(index: number, change: Partial<QuoteForm['lines'][number]>) {
    this.quoteForm.update((form) =>
      form
        ? {
            ...form,
            lines: form.lines.map((line, position) =>
              position === index ? { ...line, ...change } : line,
            ),
          }
        : form,
    );
  }

  readonly attachFile = (file: StoredFile) => {
    const form = this.quoteForm();
    if (form) this.patch({ files: [...form.files, file] });
    return !!form;
  };

  removeFile(id: string) {
    this.patch({ files: this.quoteForm()?.files.filter((file) => file.id !== id) ?? [] });
  }

  /** A revision starts with the files of the quote it replaces; the buyer removes what no longer applies. */
  private latestFiles(rfq: Rfq, quoteId: string): readonly StoredFile[] {
    const revisions = rfq.quotes.find((quote) => quote.id === quoteId)?.revisions ?? [];
    const latest = revisions.reduce<QuoteRevision | undefined>(
      (last, item) => (last && last.revisionNumber > item.revisionNumber ? last : item),
      undefined,
    );
    return (latest?.attachments ?? []).flatMap((item) =>
      item.fileId ? [{ ...item, id: item.fileId }] : [],
    );
  }

  private resetQuote(quoteId: string, supplierId: string) {
    const rfq = this.rfq();
    this.uploading.set(false); // closing the drawer cancels an upload
    this.quoteForm.set(
      rfq
        ? {
            supplierId,
            quoteId,
            currency: rfq.baseCurrency || 'BRL',
            lines: rfq.lines.map((line) => ({
              rfqLineNumber: line.lineNumber,
              quantityOffered: line.quantity,
              unitPrice: '',
            })),
            freight: '',
            discount: '',
            taxesIncluded: '',
            validUntil: rfq.deadline?.slice(0, 10) ?? '',
            deliveryDays: '',
            paymentTerms: '',
            notes: '',
            source: 'Email',
            receivedAt: '',
            files: this.latestFiles(rfq, quoteId),
          }
        : undefined,
    );
  }

  async saveQuote() {
    const form = this.quoteForm();
    if (!form || this.uploading()) return;
    const receivedAt =
      SourcingUseCases.deadlineInstant(form.receivedAt) ?? new Date().toISOString();
    const input: QuoteInput = {
      supplierId: form.supplierId || undefined,
      currency: form.currency.trim().toUpperCase(),
      lines: form.lines.filter((line) => line.unitPrice.trim()),
      freight: form.freight,
      discount: form.discount,
      taxesIncluded: form.taxesIncluded,
      validUntil: form.validUntil,
      deliveryDays: Number.parseInt(form.deliveryDays, 10) || 0,
      paymentTerms: form.paymentTerms,
      notes: form.notes,
      source: form.source,
      receivedAt,
      fileIds: form.files.map((file) => file.id),
    };
    await this.run(
      (rfq) =>
        form.quoteId
          ? this.port.reviseQuote(rfq, form.quoteId, input)
          : this.port.enterQuote(rfq, input),
      'sourcing.quoteSaved',
    );
  }

  askAward(entry: ComparisonEntry) {
    this.awardEntry.set(entry);
    this.waiverNeeded.set([]);
    this.openDrawer('award');
  }

  async award() {
    const entry = this.awardEntry();
    if (!entry) return;
    const result = await this.run(
      (rfq) =>
        this.port.award(rfq, {
          quoteRevisionId: entry.quoteRevisionId,
          justification: this.justification(),
          insufficientQuotationsReason: this.waiverNeeded().includes('insufficient')
            ? this.insufficientReason()
            : undefined,
          nonLeadingReason: this.waiverNeeded().includes('non-leading')
            ? this.nonLeadingReason()
            : undefined,
        }),
      'sourcing.awarded',
    );
    if (result) {
      this.pending.set(undefined);
      return;
    }
    const waiver = SourcingUseCases.waiverForProblem(this.error()?.code);
    if (waiver && !this.waiverNeeded().includes(waiver))
      this.waiverNeeded.update((list) => [...list, waiver]);
  }

  recordRate() {
    const currency = this.rateCurrency() || this.rfq()?.comparison?.missingRateCurrencies[0] || '';
    return this.run(
      (rfq) =>
        this.port.recordRate(rfq, {
          currency,
          rate: this.rateValue().trim(),
          quoteDate: this.rateDate(),
          reason: this.reason(),
        }),
      'sourcing.rateRecorded',
    );
  }

  async confirm(reason: string) {
    const action = this.pending();
    this.pending.set(undefined);
    if (action === 'cancel')
      await this.run((rfq) => this.port.cancel(rfq, reason), 'sourcing.cancelledNotice');
    if (action === 'close-early')
      await this.run((rfq) => this.port.close(rfq, reason), 'sourcing.closedNotice');
    if (action === 'withdraw-quote')
      await this.run(
        (rfq) => this.port.withdrawQuote(rfq, this.withdrawQuoteId(), reason),
        'sourcing.quoteWithdrawn',
      );
  }

  warningLabel(warning: string) {
    const [code, subject] = warning.split(':');
    return `${this.transloco.translate('sourcing.warnings.' + code)}${subject ? ` (${subject})` : ''}`;
  }

  private apply(rfq: Rfq) {
    this.rfq.set(rfq);
    const form = this.quoteForm();
    if (form && !SourcingUseCases.can(rfq, form.quoteId ? 'revise-quote' : 'enter-quote'))
      this.quoteForm.set(undefined);
  }

  private openDrawer(kind: 'extend' | 'award') {
    this.error.set(undefined);
    this.notice.set(undefined);
    this.pending.set(kind);
  }

  /** Runs a versioned change; on success the server representation (with its new version) replaces the local one. */
  private async run(
    action: (
      rfq: Rfq,
    ) => Promise<{ ok: true; value: Rfq } | { ok: false; error: ApplicationError }>,
    notice: string,
  ) {
    const current = this.rfq();
    if (!current) return false;
    const result = await action(current);
    if (!result.ok) {
      this.error.set(result.error);
      this.notice.set(undefined);
      return false;
    }
    this.error.set(undefined);
    this.notice.set(notice);
    this.quoteForm.set(undefined);
    this.reason.set('');
    this.apply(result.value);
    const [history, deliveries] = await Promise.all([
      this.port.history(result.value.id),
      this.port.deliveries(result.value.id),
    ]);
    if (history.ok) this.history.set(history.value);
    if (deliveries.ok) this.deliveries.set(deliveries.value);
    return true;
  }
}
