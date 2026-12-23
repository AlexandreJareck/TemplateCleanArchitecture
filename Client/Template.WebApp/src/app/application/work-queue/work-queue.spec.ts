import { describe, expect, it, vi } from 'vitest';
import type { ApprovalSummary } from '../approvals/approvals';
import { failure, success } from '../common/result';
import type { RequisitionQuery, RequisitionSummary } from '../procurement/procurement';
import type { PurchaseOrderQuery, PurchaseOrderSummary } from '../purchasing/purchasing';
import type { RfqSummary } from '../sourcing/sourcing';
import { WorkQueueUseCases, type WorkItem, type WorkQueuePorts } from './work-queue';

const page = <T>(items: readonly T[], totalItems = items.length) =>
  success({ items, page: 1, pageSize: 10, totalItems, totalPages: 1 });

const approval = {
  id: 'a1',
  requisitionNumber: 'REQ-1',
  amount: { amount: '10.00', currency: 'BRL' },
  dueAt: '2027-03-04T15:00:00Z',
} as ApprovalSummary;
const rfq = (id: string, status: RfqSummary['status']) =>
  ({
    id,
    number: `RFQ-${id}`,
    requisitionNumber: 'REQ-1',
    status,
    deadline: '2027-03-02T15:00:00Z',
    invitationCount: 3,
  }) as RfqSummary;
const requisition = (id: string) =>
  ({
    id,
    number: `REQ-${id}`,
    costCenter: { id: 'c1', code: 'CC', name: 'Support' },
    neededBy: '2027-03-10',
    estimatedTotal: { amount: '5.00', currency: 'BRL' },
  }) as RequisitionSummary;
const order = (id: string, number?: string) =>
  ({
    id,
    number,
    requisitionNumber: 'REQ-1',
    supplierName: 'Alfa',
    earliestPromisedDate: '2027-03-03',
  }) as PurchaseOrderSummary;

function ports() {
  return {
    approvals: { inbox: vi.fn(async () => page([approval])) },
    sourcing: {
      list: vi.fn(async () => page([rfq('1', 'Closed'), rfq('2', 'Published'), rfq('3', 'Draft')])),
    },
    requisitions: {
      list: vi.fn(async (query: RequisitionQuery) => page([requisition(query.status!)], 7)),
    },
    purchasing: {
      list: vi.fn(async (query: PurchaseOrderQuery) =>
        page([query.status === 'Draft' ? order('o1') : order('o2', 'PO-2')]),
      ),
    },
  } satisfies WorkQueuePorts;
}
const having =
  (...permissions: string[]) =>
  (permission: string) =>
    permissions.includes(permission);

describe('WorkQueueUseCases', () => {
  it('asks only for the work the permissions allow', async () => {
    const fakes = ports();
    const queue = await new WorkQueueUseCases(fakes).load(having('receiving.receipts.create'));
    expect(queue.items).toEqual([
      {
        kind: 'receive',
        id: 'o2',
        link: ['/receiving/orders', 'o2', 'receipts', 'new'],
        reference: 'PO-2',
        detail: 'Alfa',
        dueOn: '2027-03-03',
      },
    ]);
    expect(fakes.approvals.inbox).not.toHaveBeenCalled();
    expect(fakes.sourcing.list).not.toHaveBeenCalled();
    expect(fakes.requisitions.list).not.toHaveBeenCalled();
    expect(fakes.purchasing.list).toHaveBeenCalledTimes(1);

    expect(WorkQueueUseCases.hasSources(having('audit.read'))).toBe(false);
    expect(WorkQueueUseCases.hasSources(having('approvals.decide'))).toBe(true);
  });

  it('maps every source to its next step and counts items beyond the first page', async () => {
    const queue = await new WorkQueueUseCases(ports()).load(() => true);
    expect(queue.items.map((item) => [item.kind, item.link.join('/')])).toEqual([
      ['approve', '/approvals/a1'],
      ['choose-supplier', '/sourcing/1'],
      ['follow-quotes', '/sourcing/2'],
      ['publish-rfq', '/sourcing/3'],
      ['start-sourcing', '/sourcing'],
      ['issue-order', '/purchasing/orders/o1'],
      ['receive', '/receiving/orders/o2/receipts/new'],
      ['finish-draft', '/requisitions/Draft/edit'],
    ]);
    expect(queue.total).toBe(1 + 3 + 7 + 1 + 1 + 7);
    expect(queue.error).toBeUndefined();
    // Only an open round is bound by the quote deadline.
    expect(queue.items.filter((item) => item.dueAt).map((item) => item.kind)).toEqual([
      'approve',
      'follow-quotes',
    ]);
  });

  it('does not list submitted requisitions to a buyer who cannot read them', async () => {
    const fakes = ports();
    await new WorkQueueUseCases(fakes).load(having('sourcing.rfqs.manage'));
    expect(fakes.requisitions.list).not.toHaveBeenCalled();
  });

  it('keeps the other items when one source fails', async () => {
    const fakes = ports();
    fakes.approvals.inbox.mockResolvedValue(failure({ kind: 'unavailable', code: 'x' }) as never);
    const queue = await new WorkQueueUseCases(fakes).load(
      having('approvals.decide', 'requisitions.create'),
    );
    expect(queue.items.map((item) => item.kind)).toEqual(['finish-draft']);
    expect(queue.total).toBe(7);
    expect(queue.error?.code).toBe('x');
  });

  it('orders by deadline in the organization time zone and leaves undated steps last', () => {
    const item = (kind: WorkItem['kind'], due: Partial<WorkItem> = {}): WorkItem => ({
      kind,
      id: kind,
      link: [],
      reference: kind,
      ...due,
    });
    // 23:30 of 3 March in São Paulo is already 4 March in UTC.
    const now = Date.parse('2027-03-04T02:30:00Z');
    const result = WorkQueueUseCases.schedule(
      [
        item('finish-draft'),
        item('issue-order'),
        item('start-sourcing', { dueOn: '2027-03-10' }),
        item('receive', { dueOn: '2027-03-03' }),
        item('approve', { dueAt: '2027-03-04T02:00:00Z' }),
        item('follow-quotes', { dueAt: 'not a date' }),
      ],
      now,
      'America/Sao_Paulo',
    );
    expect(result.map((entry) => [entry.kind, entry.due, entry.dueDay])).toEqual([
      ['approve', 'overdue', '2027-03-03'],
      ['receive', 'today', '2027-03-03'],
      ['start-sourcing', 'later', '2027-03-10'],
      ['issue-order', 'none', undefined],
      ['follow-quotes', 'none', undefined],
      ['finish-draft', 'none', undefined],
    ]);
  });
});
