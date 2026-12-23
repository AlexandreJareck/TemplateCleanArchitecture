import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import {
  ApprovalUseCases,
  type ApprovalSummary,
  type DueState,
} from '@application/approvals/approvals';
import type { ApplicationError } from '@application/common/application-error';
import type { Page } from '@application/master-data/master-data';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HlmButton } from '@presentation/shared-ui/button';
import { MoneyPipe, ProblemFeedback } from '../shared/procurement-ui';
import {
  countByFilter,
  FilterPills,
  Pager,
  type FilterCounts,
  type FilterOption,
} from '../shared/list-controls';
import { APPROVAL_PORT } from '../state/ports';
import { HlmTableImports } from '@presentation/shared-ui/table';
import { InstantPipe, CodeLabelPipe } from '../shared/display';

const EMPTY: Page<ApprovalSummary> = {
  items: [],
  page: 1,
  pageSize: 20,
  totalItems: 0,
  totalPages: 0,
};

const ESCALATED = 'escalated';
const FILTERS: readonly FilterOption[] = [
  { value: '', labelKey: 'common.all' },
  { value: ESCALATED, labelKey: 'approvals.escalatedFilter' },
];

/**
 * Approval inbox (Phase 31, `/approvals/inbox`): pending steps assigned to the caller or to one of the caller's role
 * groups, ordered by due time, with the escalation and deadline state the server computed. Opening a row leads to the
 * detail, where the server-computed `allowedActions` decide what can be done.
 */
@Component({
  selector: 'app-approvals-inbox-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    CodeLabelPipe,
    InstantPipe,
    ...HlmTableImports,
    TranslocoPipe,
    RouterLink,
    HlmButton,
    MoneyPipe,
    ProblemFeedback,
    FilterPills,
    Pager,
  ],
  templateUrl: './approvals-inbox.page.html',
  styleUrls: ['./data-pages.css', './list-pages.css'],
})
export class ApprovalsInboxPage {
  private readonly approvals = inject(APPROVAL_PORT);
  private readonly transloco = inject(TranslocoService);

  readonly items = signal<Page<ApprovalSummary>>(EMPTY);
  readonly filters = FILTERS;
  readonly filter = signal('');
  readonly counts = signal<FilterCounts>({});
  readonly error = signal<ApplicationError | undefined>(undefined);

  constructor() {
    void this.load();
  }

  async load() {
    await Promise.all([this.loadPage(), this.loadCounts()]);
  }

  private request(page: number, pageSize: number, filter: string) {
    return this.approvals.inbox({
      page,
      pageSize,
      status: 'Pending',
      escalated: filter === ESCALATED ? true : undefined,
    });
  }

  private async loadCounts() {
    this.counts.set(await countByFilter(FILTERS, (filter) => this.request(1, 1, filter)));
  }

  private async loadPage() {
    const result = await this.request(this.items().page, 50, this.filter());
    if (!result.ok) return this.error.set(result.error);
    this.error.set(undefined);
    this.items.set(result.value);
  }

  changeFilter(value: string) {
    this.filter.set(value);
    this.items.update((page) => ({ ...page, page: 1 }));
    void this.loadPage();
  }

  move(delta: number) {
    this.items.update((page) => ({ ...page, page: page.page + delta }));
    void this.loadPage();
  }

  due(dueAt: string | undefined): DueState {
    return ApprovalUseCases.dueState(dueAt, Date.now());
  }
}
