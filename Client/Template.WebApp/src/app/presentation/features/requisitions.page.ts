import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import type { ApplicationError } from '@application/common/application-error';
import type { Page } from '@application/master-data/master-data';
import {
  RequisitionUseCases,
  type RequisitionScope,
  type RequisitionSummary,
} from '@application/procurement/procurement';
import { TranslocoPipe } from '@jsverse/transloco';
import { NgIcon, provideIcons } from '@ng-icons/core';
import { lucidePlus, lucideSearch } from '@ng-icons/lucide';
import { HlmButton } from '@presentation/shared-ui/button';
import { HlmInput } from '@presentation/shared-ui/input';
import { PermissionDirective } from '../security/permission.directive';
import { MoneyPipe, ProblemFeedback, StatusBadge } from '../shared/procurement-ui';
import {
  countByFilter,
  FilterPills,
  Pager,
  type FilterCounts,
  type FilterOption,
} from '../shared/list-controls';
import { REQUISITION_PORT } from '../state/ports';
import { HlmTableImports } from '@presentation/shared-ui/table';
import { LocalDatePipe } from '../shared/display';

const OPEN_STATUSES = [
  'Draft',
  'Submitted',
  'InSourcing',
  'PendingApproval',
  'Approved',
  'Ordered',
] as const;

const FILTERS: readonly FilterOption[] = [
  { value: '', labelKey: 'common.all' },
  ...OPEN_STATUSES.map((status) => ({ value: status, labelKey: `statuses.${status}` })),
  { value: 'Closed,Rejected,Cancelled,Expired', labelKey: 'requisition.finished' },
];

/** My requisitions (`scope=mine`) and team requisitions (`scope=visible`, REQ-011) with server paging and filters. */
@Component({
  selector: 'app-requisitions-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    LocalDatePipe,
    ...HlmTableImports,
    RouterLink,
    TranslocoPipe,
    HlmButton,
    HlmInput,
    PermissionDirective,
    MoneyPipe,
    ProblemFeedback,
    StatusBadge,
    NgIcon,
    FilterPills,
    Pager,
  ],
  providers: [provideIcons({ lucidePlus, lucideSearch })],
  templateUrl: './requisitions.page.html',
  styleUrls: ['./data-pages.css', './list-pages.css'],
})
export class RequisitionsPage {
  private readonly useCases = new RequisitionUseCases(inject(REQUISITION_PORT));
  private readonly scope: RequisitionScope =
    inject(ActivatedRoute).snapshot.data['scope'] === 'visible' ? 'visible' : 'mine';
  readonly titleKey = this.scope === 'mine' ? 'nav.myRequisitions' : 'nav.teamRequisitions';
  readonly filters = FILTERS;
  readonly page = signal<Page<RequisitionSummary>>({
    items: [],
    page: 1,
    pageSize: 20,
    totalItems: 0,
    totalPages: 0,
  });
  readonly loading = signal(true);
  readonly error = signal<ApplicationError | undefined>(undefined);
  readonly query = signal('');
  readonly status = signal('');
  readonly counts = signal<FilterCounts>({});
  /** The search of the list on screen, which may differ from the text being typed. */
  private readonly applied = signal('');
  protected readonly filtered = computed(() => !!this.status() || !!this.applied());
  /** Shown only when every open status was counted, so the total is never partial. */
  protected readonly summary = computed(() => {
    const counts = OPEN_STATUSES.map((status) => this.counts()[status]);
    if (this.applied() || counts.some((count) => count === undefined)) return undefined;
    return {
      open: counts.reduce<number>((sum, count) => sum + (count ?? 0), 0),
      approval: this.counts()['PendingApproval'],
    };
  });

  constructor() {
    void this.load();
  }

  async load() {
    await Promise.all([this.loadPage(), this.loadCounts()]);
  }

  private async loadCounts() {
    const q = this.applied();
    const counts = await countByFilter(FILTERS, (status) =>
      this.useCases.list({ scope: this.scope, page: 1, pageSize: 1, q, status }),
    );
    // A slower answer for an older search must not replace the current numbers.
    if (q === this.applied()) this.counts.set(counts);
  }

  private async loadPage() {
    this.loading.set(true);
    const result = await this.useCases.list({
      scope: this.scope,
      page: this.page().page,
      pageSize: 20,
      q: this.applied(),
      status: this.status(),
      sort: '-createdAt',
    });
    this.loading.set(false);
    if (result.ok) {
      this.page.set(result.value);
      this.error.set(undefined);
    } else this.error.set(result.error);
  }

  search() {
    this.applied.set(this.query().trim());
    this.page.update((value) => ({ ...value, page: 1 }));
    void this.load();
  }

  filter(status: string) {
    this.status.set(status);
    this.page.update((value) => ({ ...value, page: 1 }));
    void this.loadPage();
  }

  move(delta: number) {
    this.page.update((value) => ({ ...value, page: value.page + delta }));
    void this.loadPage();
  }
}
