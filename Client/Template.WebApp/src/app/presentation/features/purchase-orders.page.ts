import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import type { ApplicationError } from '@application/common/application-error';
import type { Page } from '@application/master-data/master-data';
import type { PurchaseOrderSummary } from '@application/purchasing/purchasing';
import { TranslocoPipe } from '@jsverse/transloco';
import { NgIcon, provideIcons } from '@ng-icons/core';
import { lucideSearch } from '@ng-icons/lucide';
import { HlmButton } from '@presentation/shared-ui/button';
import { HlmInput } from '@presentation/shared-ui/input';
import { MoneyPipe, ProblemFeedback, StatusBadge } from '../shared/procurement-ui';
import {
  countByFilter,
  FilterPills,
  Pager,
  type FilterCounts,
  type FilterOption,
} from '../shared/list-controls';
import { PURCHASING_PORT } from '../state/ports';
import { HlmTableImports } from '@presentation/shared-ui/table';
import { LocalDatePipe } from '../shared/display';

const EMPTY: Page<PurchaseOrderSummary> = {
  items: [],
  page: 1,
  pageSize: 20,
  totalItems: 0,
  totalPages: 0,
};

const AWAITING_RECEIPT = 'Issued,PartiallyReceived';
const FILTERS: readonly FilterOption[] = [
  'Draft',
  AWAITING_RECEIPT,
  'Completed',
  'Cancelled',
  '',
].map((value) => ({ value, labelKey: `purchasing.filters.${value || 'all'}` }));

/**
 * Purchase-order work queues (Phase 32). `/purchasing/orders` opens on the approved-order queue (Draft orders created
 * from approved awards) with the other states one filter away; `/receiving/queue` lists issued orders awaiting
 * receipt. Prices appear only when the server returns them (PUR-011); every action is decided on the detail screen
 * from the server's `allowedActions`.
 */
@Component({
  selector: 'app-purchase-orders-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    LocalDatePipe,
    ...HlmTableImports,
    TranslocoPipe,
    RouterLink,
    HlmButton,
    HlmInput,
    MoneyPipe,
    ProblemFeedback,
    StatusBadge,
    NgIcon,
    FilterPills,
    Pager,
  ],
  providers: [provideIcons({ lucideSearch })],
  templateUrl: './purchase-orders.page.html',
  styleUrls: ['./data-pages.css', './list-pages.css'],
})
export class PurchaseOrdersPage {
  private readonly purchasing = inject(PURCHASING_PORT);

  /** Route data `receiving: true` selects the receiving-queue variant. */
  readonly receiving = signal(inject(ActivatedRoute).snapshot.data['receiving'] === true);
  readonly filters = FILTERS;
  readonly counts = signal<FilterCounts>({});
  readonly items = signal<Page<PurchaseOrderSummary>>(EMPTY);
  readonly status = signal<string>('Draft');
  readonly query = signal('');
  /** The search of the list on screen, which may differ from the text being typed. */
  private applied = '';
  readonly error = signal<ApplicationError | undefined>(undefined);

  constructor() {
    void this.load();
  }

  async load() {
    await Promise.all([this.loadPage(), this.receiving() ? undefined : this.loadCounts()]);
  }

  private async loadCounts() {
    const q = this.applied;
    const counts = await countByFilter(FILTERS, (status) =>
      this.purchasing.list({ page: 1, pageSize: 1, status, q }),
    );
    // A slower answer for an older search must not replace the current numbers.
    if (q === this.applied) this.counts.set(counts);
  }

  private async loadPage() {
    const status = this.receiving() ? AWAITING_RECEIPT : this.status();
    const result = await this.purchasing.list({
      page: this.items().page,
      pageSize: 50,
      status,
      q: this.applied,
    });
    if (!result.ok) return this.error.set(result.error);
    this.error.set(undefined);
    this.items.set(result.value);
  }

  changeStatus(value: string) {
    this.status.set(value);
    this.items.update((page) => ({ ...page, page: 1 }));
    void this.loadPage();
  }

  search() {
    this.applied = this.query().trim();
    this.items.update((page) => ({ ...page, page: 1 }));
    void this.load();
  }

  move(delta: number) {
    this.items.update((page) => ({ ...page, page: page.page + delta }));
    void this.loadPage();
  }
}
