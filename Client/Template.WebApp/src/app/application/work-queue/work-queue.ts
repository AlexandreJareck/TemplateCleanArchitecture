import type { ApprovalPort } from '../approvals/approvals';
import type { ApplicationError } from '../common/application-error';
import type { Result } from '../common/result';
import type { Page } from '../master-data/master-data';
import type { Money, RequisitionPort } from '../procurement/procurement';
import type { PurchasingPort } from '../purchasing/purchasing';
import type { RfqStatus, SourcingPort } from '../sourcing/sourcing';
import { localDayOf, nextLocalDate, startOfLocalDayUtc } from '../../domain/date-display';

/** What the signed-in user can do next, in the order used to break ties between items without a due time. */
export const WORK_KINDS = [
  'approve',
  'choose-supplier',
  'issue-order',
  'receive',
  'start-sourcing',
  'publish-rfq',
  'follow-quotes',
  'finish-draft',
] as const;
export type WorkKind = (typeof WORK_KINDS)[number];

export interface WorkItem {
  readonly kind: WorkKind;
  readonly id: string;
  readonly link: readonly string[];
  readonly reference: string;
  /** Server-provided context: supplier or cost center name. */
  readonly detail?: string;
  readonly invitations?: number;
  readonly amount?: Money;
  /** UTC instant (`dueAt`) or business date (`dueOn`); neither means the step has no deadline. */
  readonly dueAt?: string;
  readonly dueOn?: string;
}

export type WorkDue = 'overdue' | 'today' | 'later' | 'none';

export interface ScheduledWorkItem extends WorkItem {
  readonly due: WorkDue;
  /** Business date of the deadline in the organization time zone. */
  readonly dueDay?: string;
}

export interface WorkQueue {
  readonly items: readonly WorkItem[];
  /** All pending items on the server, including those beyond the first page of a source. */
  readonly total: number;
  /** First source that failed; the items of the others are still valid. */
  readonly error?: ApplicationError;
}

export interface WorkQueuePorts {
  readonly approvals: Pick<ApprovalPort, 'inbox'>;
  readonly sourcing: Pick<SourcingPort, 'list'>;
  readonly requisitions: Pick<RequisitionPort, 'list'>;
  readonly purchasing: Pick<PurchasingPort, 'list'>;
}

const PAGE_SIZE = 10;
/** Orders cannot be sorted by promised date on the server, so the largest page is ordered here. */
const RECEIVING_PAGE_SIZE = 100;
const RFQ_KINDS: Partial<Record<RfqStatus, WorkKind>> = {
  Draft: 'publish-rfq',
  Published: 'follow-quotes',
  Closed: 'choose-supplier',
};

interface Source {
  readonly items: readonly WorkItem[];
  readonly total: number;
  readonly error?: ApplicationError;
}

/** Builds one queue from the existing list endpoints; every source is requested only with its permission. */
export class WorkQueueUseCases {
  constructor(private readonly ports: WorkQueuePorts) {}

  /** Whether the user has any kind of pending work to look for. */
  static hasSources(can: (permission: string) => boolean) {
    return [
      'approvals.decide',
      'sourcing.rfqs.manage',
      'purchasing.orders.issue',
      'receiving.receipts.create',
      'requisitions.create',
    ].some(can);
  }

  async load(can: (permission: string) => boolean): Promise<WorkQueue> {
    const sources: Promise<Source>[] = [];
    if (can('approvals.decide')) sources.push(this.approvals());
    if (can('sourcing.rfqs.manage')) {
      sources.push(this.rfqs());
      if (can('requisitions.read-all')) sources.push(this.submittedRequisitions());
    }
    if (can('purchasing.orders.issue')) sources.push(this.draftOrders());
    if (can('receiving.receipts.create')) sources.push(this.expectedDeliveries());
    if (can('requisitions.create')) sources.push(this.draftRequisitions());
    const loaded = await Promise.all(sources);
    return {
      items: loaded.flatMap((source) => source.items),
      total: loaded.reduce((sum, source) => sum + source.total, 0),
      error: loaded.find((source) => source.error)?.error,
    };
  }

  /** Orders by deadline, then by kind; a business date lasts until its day ends in the organization time zone. */
  static schedule(
    items: readonly WorkItem[],
    now: number,
    timeZone: string,
  ): readonly ScheduledWorkItem[] {
    const today = localDayOf(now, timeZone);
    return items
      .map((item) => {
        const limit = deadline(item, timeZone);
        const dueDay =
          item.dueOn ?? (limit === undefined ? undefined : localDayOf(limit, timeZone));
        const due: WorkDue =
          limit === undefined
            ? 'none'
            : limit <= now
              ? 'overdue'
              : dueDay === today
                ? 'today'
                : 'later';
        return { limit: limit ?? Number.POSITIVE_INFINITY, item: { ...item, due, dueDay } };
      })
      .sort((a, b) =>
        a.limit === b.limit
          ? WORK_KINDS.indexOf(a.item.kind) - WORK_KINDS.indexOf(b.item.kind)
          : a.limit - b.limit,
      )
      .map((entry) => entry.item);
  }

  private async approvals() {
    return source(
      await this.ports.approvals.inbox({ page: 1, pageSize: PAGE_SIZE, status: 'Pending' }),
      (item) => ({
        kind: 'approve',
        id: item.id,
        link: ['/approvals', item.id],
        reference: item.requisitionNumber,
        amount: item.amount,
        dueAt: item.dueAt,
      }),
    );
  }

  private async rfqs() {
    return source(
      await this.ports.sourcing.list({
        page: 1,
        pageSize: PAGE_SIZE,
        status: Object.keys(RFQ_KINDS).join(','),
        sort: 'deadline',
      }),
      (item) => {
        const kind = RFQ_KINDS[item.status] ?? 'follow-quotes';
        return {
          kind,
          id: item.id,
          link: ['/sourcing', item.id],
          reference: item.number,
          invitations: item.invitationCount,
          // After closing, the quote deadline is in the past and no longer the deadline of the next step.
          dueAt: kind === 'follow-quotes' ? item.deadline : undefined,
        };
      },
    );
  }

  private async submittedRequisitions() {
    return source(
      await this.ports.requisitions.list({
        scope: 'visible',
        page: 1,
        pageSize: PAGE_SIZE,
        status: 'Submitted',
        sort: 'neededBy',
      }),
      (item) => ({
        kind: 'start-sourcing',
        id: item.id,
        link: ['/sourcing'],
        reference: item.number,
        detail: item.costCenter.name,
        amount: item.estimatedTotal,
        dueOn: item.neededBy,
      }),
    );
  }

  private async draftOrders() {
    return source(
      await this.ports.purchasing.list({ page: 1, pageSize: PAGE_SIZE, status: 'Draft' }),
      (item) => ({
        kind: 'issue-order',
        id: item.id,
        link: ['/purchasing/orders', item.id],
        reference: item.requisitionNumber,
        detail: item.supplierName,
        amount: item.total,
      }),
    );
  }

  private async expectedDeliveries() {
    return source(
      await this.ports.purchasing.list({
        page: 1,
        pageSize: RECEIVING_PAGE_SIZE,
        status: 'Issued,PartiallyReceived',
      }),
      (item) => ({
        kind: 'receive',
        id: item.id,
        link: ['/receiving/orders', item.id, 'receipts', 'new'],
        reference: item.number ?? item.requisitionNumber,
        detail: item.supplierName,
        dueOn: item.earliestPromisedDate,
      }),
    );
  }

  private async draftRequisitions() {
    return source(
      await this.ports.requisitions.list({
        scope: 'mine',
        page: 1,
        pageSize: PAGE_SIZE,
        status: 'Draft',
        sort: '-createdAt',
      }),
      (item) => ({
        kind: 'finish-draft',
        id: item.id,
        link: ['/requisitions', item.id, 'edit'],
        reference: item.number,
        detail: item.costCenter.name,
        amount: item.estimatedTotal,
      }),
    );
  }
}

function source<T>(result: Result<Page<T>>, map: (item: T) => WorkItem): Source {
  return result.ok
    ? { items: result.value.items.map(map), total: result.value.totalItems }
    : { items: [], total: 0, error: result.error };
}

function deadline(item: WorkItem, timeZone: string): number | undefined {
  const next = item.dueOn && nextLocalDate(item.dueOn);
  const value = item.dueAt ?? (next ? startOfLocalDayUtc(next, timeZone) : undefined);
  const instant = value ? Date.parse(value) : Number.NaN;
  return Number.isNaN(instant) ? undefined : instant;
}
