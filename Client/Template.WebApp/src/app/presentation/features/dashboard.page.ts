import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import type {
  Money,
  RequisitionStatus,
  RequisitionSummary,
} from '@application/procurement/procurement';
import {
  WorkQueueUseCases,
  type ScheduledWorkItem,
  type WorkKind,
  type WorkQueue,
} from '@application/work-queue/work-queue';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { NgIcon, provideIcons } from '@ng-icons/core';
import {
  lucideArrowRight,
  lucideBuilding2,
  lucideCircleCheck,
  lucideFileText,
  lucidePackage,
  lucidePackageCheck,
  lucidePlus,
  lucideScale,
  lucideShieldCheck,
  lucideShoppingCart,
  lucideTruck,
} from '@ng-icons/lucide';
import { HlmButton } from '@presentation/shared-ui/button';
import { HlmSkeleton } from '@presentation/shared-ui/skeleton';
import { formatDayAndMonth, formatLocalDate, localDayOf } from '../../domain/date-display';
import { LocalDatePipe } from '../shared/display';
import { MoneyPipe, StatusBadge } from '../shared/procurement-ui';
import { OrganizationContext } from '../state/organization.context';
import {
  APPROVAL_PORT,
  BUDGET_PORT,
  MASTER_DATA_PORT,
  PURCHASING_PORT,
  REQUISITION_PORT,
  SOURCING_PORT,
} from '../state/ports';
import { SessionFacade } from '../state/session.facade';

const NEXT_ITEMS = 4;
const RECENT_ITEMS = 5;
const BUDGET_ITEMS = 3;
/** Share of the allocation from which the panel says, in words, that the balance is almost gone. */
const NEAR_LIMIT_PERCENT = 90;

const IN_PROGRESS: readonly RequisitionStatus[] = [
  'Draft',
  'Submitted',
  'InSourcing',
  'PendingApproval',
  'Approved',
  'Ordered',
];

const WORK_ICONS: Readonly<Record<WorkKind, string>> = {
  approve: 'lucideCircleCheck',
  'choose-supplier': 'lucideScale',
  'issue-order': 'lucideShoppingCart',
  receive: 'lucidePackageCheck',
  'start-sourcing': 'lucideScale',
  'publish-rfq': 'lucideScale',
  'follow-quotes': 'lucideScale',
  'finish-draft': 'lucideFileText',
};

/** Shortcuts for users without a work queue (administration and audit); everyone else starts from their tasks. */
const CARDS = [
  {
    labelKey: 'nav.departments',
    descriptionKey: 'dashboard.cards.departments',
    link: '/organization/departments',
    icon: 'lucideBuilding2',
    tone: 'magenta',
    permission: 'organization.read',
  },
  {
    labelKey: 'nav.suppliers',
    descriptionKey: 'dashboard.cards.suppliers',
    link: '/suppliers',
    icon: 'lucideTruck',
    tone: 'yellow',
    permission: 'suppliers.read',
  },
  {
    labelKey: 'nav.items',
    descriptionKey: 'dashboard.cards.items',
    link: '/catalog/items',
    icon: 'lucidePackage',
    tone: 'blue',
    permission: 'catalog.read',
  },
  {
    labelKey: 'nav.audit',
    descriptionKey: 'dashboard.cards.audit',
    link: '/audit',
    icon: 'lucideShieldCheck',
    tone: 'mint',
    permission: 'audit.read',
  },
] as const;

interface BudgetEntry {
  readonly id: string;
  readonly name: string;
  readonly percent: number;
  readonly near: boolean;
  readonly available: Money;
}

/** Home page: the next task first, then the rest of the queue, requisitions in progress, budget and recent items. */
@Component({
  selector: 'app-dashboard-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    RouterLink,
    TranslocoPipe,
    NgIcon,
    HlmButton,
    HlmSkeleton,
    LocalDatePipe,
    MoneyPipe,
    StatusBadge,
  ],
  providers: [
    provideIcons({
      lucideArrowRight,
      lucideBuilding2,
      lucideCircleCheck,
      lucideFileText,
      lucidePackage,
      lucidePackageCheck,
      lucidePlus,
      lucideScale,
      lucideShieldCheck,
      lucideShoppingCart,
      lucideTruck,
    }),
  ],
  templateUrl: './dashboard.page.html',
  styleUrl: './dashboard.page.css',
})
export class DashboardPage {
  protected readonly session = inject(SessionFacade);
  private readonly transloco = inject(TranslocoService);
  private readonly organization = inject(OrganizationContext);
  private readonly requisitions = inject(REQUISITION_PORT);
  private readonly budgets = inject(BUDGET_PORT);
  private readonly masterData = inject(MASTER_DATA_PORT);
  private readonly workQueue = new WorkQueueUseCases({
    approvals: inject(APPROVAL_PORT),
    sourcing: inject(SOURCING_PORT),
    requisitions: this.requisitions,
    purchasing: inject(PURCHASING_PORT),
  });
  private readonly can = (permission: string) => this.session.can(permission);
  private readonly now = signal(Date.now());

  protected readonly icons = WORK_ICONS;
  protected readonly hasQueue = WorkQueueUseCases.hasSources(this.can);
  readonly queue = signal<WorkQueue | undefined>(undefined);
  readonly progress = signal<readonly { status: RequisitionStatus; count: number }[]>([]);
  readonly budget = signal<{ period: string; entries: readonly BudgetEntry[] } | undefined>(
    undefined,
  );
  readonly recent = signal<readonly RequisitionSummary[]>([]);
  private readonly panelFailed = signal(false);

  protected readonly failed = computed(() => this.panelFailed() || !!this.queue()?.error);
  private readonly scheduled = computed(() =>
    WorkQueueUseCases.schedule(this.queue()?.items ?? [], this.now(), this.organization.timeZone()),
  );
  protected readonly first = computed(() => this.scheduled()[0]);
  protected readonly next = computed(() => this.scheduled().slice(1, 1 + NEXT_ITEMS));
  protected readonly hidden = computed(() =>
    Math.max(0, (this.queue()?.total ?? 0) - 1 - this.next().length),
  );
  protected readonly progressTotal = computed(() =>
    this.progress().reduce((sum, entry) => sum + entry.count, 0),
  );
  protected readonly cards = computed(() =>
    this.hasQueue ? [] : CARDS.filter((card) => this.can(card.permission)),
  );

  constructor() {
    void this.load();
  }

  async load() {
    this.now.set(Date.now());
    this.panelFailed.set(false);
    await Promise.all([this.loadQueue(), this.loadRequisitions(), this.loadBudget()]);
  }

  protected today() {
    return formatDayAndMonth(
      localDayOf(this.now(), this.organization.timeZone()),
      this.transloco.getActiveLang(),
    );
  }

  protected dueLabel(item: ScheduledWorkItem) {
    return this.transloco.translate(`dashboard.due.${item.due}`, {
      date: formatLocalDate(item.dueDay, this.transloco.getActiveLang()),
    });
  }

  protected describe(item: ScheduledWorkItem) {
    const count = item.invitations;
    const context =
      count === undefined
        ? item.detail
        : this.transloco.translate(
            count === 1 ? 'dashboard.invitationsOne' : 'dashboard.invitations',
            { count },
          );
    return context ? `${item.reference} · ${context}` : item.reference;
  }

  /** The visible action text repeats between rows, so assistive technology also hears what it applies to. */
  protected actionLabel(item: ScheduledWorkItem) {
    return `${this.transloco.translate(`dashboard.work.${item.kind}.action`)}: ${item.reference}`;
  }

  private async loadQueue() {
    if (this.hasQueue) this.queue.set(await this.workQueue.load(this.can));
  }

  private async loadRequisitions() {
    const seesOthers = this.can('requisitions.read-all') || this.can('requisitions.read-team');
    if (!seesOthers && !this.can('requisitions.create')) return;
    const scope = seesOthers ? 'visible' : 'mine';
    const [recent, ...counts] = await Promise.all([
      this.requisitions.list({ scope, page: 1, pageSize: RECENT_ITEMS, sort: '-createdAt' }),
      // The page total is the server's count of the status; the single row is not used.
      ...IN_PROGRESS.map((status) =>
        this.requisitions.list({ scope, page: 1, pageSize: 1, status }),
      ),
    ]);
    if (recent.ok) this.recent.set(recent.value.items);
    // A partial set of counts would show a wrong total, so the panel needs all of them.
    const totals = counts.flatMap((result) => (result.ok ? [result.value.totalItems] : []));
    const complete = totals.length === IN_PROGRESS.length;
    this.progress.set(
      complete ? IN_PROGRESS.map((status, index) => ({ status, count: totals[index]! })) : [],
    );
    if (!recent.ok || !complete) this.panelFailed.set(true);
  }

  /** The allocations with the lowest balance come ordered from the server; only the share is computed for display. */
  private async loadBudget() {
    if (!this.can('budget.read')) return;
    const periods = await this.budgets.listPeriods({ page: 1, pageSize: 100 });
    if (!periods.ok) return this.panelFailed.set(true);
    const today = localDayOf(this.now(), this.organization.timeZone());
    const open = periods.value.items.filter((period) => period.status === 'Open');
    const period =
      open.find((candidate) => candidate.startDate <= today && today <= candidate.endDate) ??
      open[0];
    if (!period) return;
    const [allocations, costCenters] = await Promise.all([
      this.budgets.listAllocations({
        page: 1,
        pageSize: 20,
        fiscalPeriodId: period.id,
        sort: 'available',
      }),
      this.masterData.list('cost-centers', { page: 1, pageSize: 100, sort: 'code' }),
    ]);
    if (!allocations.ok || !costCenters.ok) return this.panelFailed.set(true);
    const names = new Map(costCenters.value.items.map((item) => [item.id, item.name]));
    const entries = allocations.value.items
      .filter(
        (allocation) => allocation.status === 'Active' && Number(allocation.amount.amount) > 0,
      )
      .slice(0, BUDGET_ITEMS)
      .map((allocation) => {
        const used = 1 - Number(allocation.available.amount) / Number(allocation.amount.amount);
        // Rounded down so 99.9% never reads as a fully used budget.
        const percent = Math.min(100, Math.max(0, Math.floor(used * 100)));
        return {
          id: allocation.id,
          name: names.get(allocation.costCenterId) ?? period.code,
          percent,
          near: percent >= NEAR_LIMIT_PERCENT,
          available: allocation.available,
        };
      });
    this.budget.set(entries.length > 0 ? { period: period.code, entries } : undefined);
  }
}
