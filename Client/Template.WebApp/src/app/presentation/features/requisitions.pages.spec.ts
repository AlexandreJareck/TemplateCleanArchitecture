import type { Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { success } from '@application/common/result';
import type {
  Requisition,
  RequisitionPort,
  RequisitionSummary,
  TimelineEntry,
} from '@application/procurement/procurement';
import { REQUISITION_PORT } from '../state/ports';
import {
  action,
  click,
  chooseFiles,
  find,
  page,
  problem,
  provideTestFiles,
  provideTestRoute,
  provideTestSession,
  provideTestTransloco,
  settle,
  text,
  type,
} from '../testing/presentation-test-kit';
import { RequisitionDetailPage } from './requisition-detail.page';
import { RequisitionsPage } from './requisitions.page';

const summary: RequisitionSummary = {
  id: 'r1',
  number: 'REQ-2026-000001',
  costCenter: { id: 'cc1', code: 'TEC', name: 'Tecnologia' },
  neededBy: '2027-01-31',
  estimatedTotal: { amount: '1800.00', currency: 'BRL' },
  status: 'Submitted',
  revision: 1,
  createdAt: '2026-12-01T12:00:00Z',
  version: '3',
};

const requisition: Requisition = {
  ...summary,
  requesterId: 'u1',
  currency: 'BRL',
  purpose: 'Notebooks do suporte',
  lines: [
    {
      lineNumber: 1,
      description: 'Notebook 14',
      kind: 'Good',
      categoryId: 'c1',
      categoryCode: 'TI',
      unitOfMeasureId: 'un',
      unitCode: 'UN',
      quantity: '2',
      estimatedUnitPrice: { amount: '900.00', currency: 'BRL' },
      lineTotal: { amount: '1800.00', currency: 'BRL' },
    },
  ],
  attachments: [
    {
      id: 'f1',
      fileName: 'escopo.pdf',
      mediaType: 'application/pdf',
      length: 2048,
      locked: false,
    },
  ],
  submissions: [],
  allowedActions: ['withdraw', 'cancel', 'copy'],
};

function requisitionPort(current = requisition, timeline: readonly TimelineEntry[] = []) {
  return {
    list: vi.fn(async () => success({ ...page([summary]), totalPages: 3 })),
    get: vi.fn(async () => success(current)),
    history: vi.fn(async () => success(timeline)),
    availability: vi.fn(async () => success({ hasOpenAllocation: false, asOfDate: '2026-12-01' })),
    withdraw: vi.fn(async () => success(current)),
    cancel: vi.fn(async () => success(current)),
    addAttachment: vi.fn<RequisitionPort['addAttachment']>(async () => success(current)),
    removeAttachment: vi.fn<RequisitionPort['removeAttachment']>(async () => success(current)),
    copy: vi.fn(async () => success({ ...current, id: 'r2' })),
  };
}

async function render<T>(
  component: Type<T>,
  port = requisitionPort(),
  permissions: readonly string[] = [],
  data: Record<string, unknown> = {},
) {
  TestBed.configureTestingModule({
    imports: [component],
    providers: [
      ...provideTestTransloco(),
      ...provideTestRoute({ id: 'r1' }, data),
      ...provideTestSession(permissions),
      provideTestFiles(),
      { provide: REQUISITION_PORT, useValue: port as unknown as RequisitionPort },
    ],
  });
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const fixture = TestBed.createComponent(component);
  await settle(fixture);
  return { fixture, port, navigate, root: fixture.nativeElement as HTMLElement };
}

describe('RequisitionsPage (REQ-011)', () => {
  it('queries the scope of the route', async () => {
    const mine = await render(RequisitionsPage, undefined, ['requisitions.create']);
    expect(mine.port.list).toHaveBeenCalledWith(
      expect.objectContaining({ scope: 'mine', page: 1, sort: '-createdAt' }),
      undefined,
    );
    expect(action(mine.root, 'requisition.new')).toBeDefined();
    TestBed.resetTestingModule();

    const team = await render(RequisitionsPage, undefined, [], { scope: 'visible' });
    expect(team.port.list).toHaveBeenCalledWith(
      expect.objectContaining({ scope: 'visible' }),
      undefined,
    );
    expect(text(team.root.querySelector('h1'))).toBe('nav.teamRequisitions');
    expect(action(team.root, 'requisition.new')).toBeUndefined();
  });

  it('pages on the server and returns to the first page on a new search', async () => {
    const { fixture, root, port } = await render(RequisitionsPage);
    port.list.mockImplementation((async (query: { page: number }) =>
      success({ ...page([summary]), page: query.page, totalPages: 3 })) as never);
    click(root, 'common.search');
    await settle(fixture);
    expect(action(root, 'common.previous')!.disabled).toBe(true);
    click(root, 'common.next');
    await settle(fixture);
    expect(port.list).toHaveBeenLastCalledWith(expect.objectContaining({ page: 2 }), undefined);

    find(root, '[data-filter=Submitted]').click();
    await settle(fixture);
    expect(port.list).toHaveBeenLastCalledWith(
      expect.objectContaining({ page: 1, status: 'Submitted' }),
      undefined,
    );

    type(root, 'input', ' 000001 ');
    click(root, 'common.search');
    await settle(fixture);
    expect(port.list).toHaveBeenCalledWith(
      expect.objectContaining({ page: 1, pageSize: 20, q: '000001', status: 'Submitted' }),
      undefined,
    );
  });

  it('sums the open requisitions from the server counts, and only when all are known', async () => {
    const { fixture, root, port } = await render(RequisitionsPage);
    const counts: Record<string, number> = { Draft: 4, PendingApproval: 3 };
    port.list.mockImplementation((async (query: { pageSize: number; status: string }) =>
      success({
        ...page([summary]),
        totalItems: query.pageSize === 1 ? (counts[query.status] ?? 0) : 7,
      })) as never);
    await fixture.componentInstance.load();
    await settle(fixture);
    expect(text(find(root, '[data-filter=Draft] .count'))).toBe('4');
    expect(root.querySelector('.page-head p')).not.toBeNull();

    port.list.mockImplementation((async (query: { pageSize: number; status: string }) =>
      query.status === 'Draft' ? problem('unavailable', 'x') : success(page([summary]))) as never);
    await fixture.componentInstance.load();
    await settle(fixture);
    expect(root.querySelector('[data-filter=Draft] .count')).toBeNull();
    expect(root.querySelector('.page-head p')).toBeNull();
  });

  it('shows an empty state and a failure', async () => {
    const { fixture, root, port } = await render(RequisitionsPage);
    port.list.mockResolvedValue(success({ ...page([]), totalPages: 0 }));
    click(root, 'common.search');
    await settle(fixture);
    expect(text(root.querySelector('.empty'))).toContain('requisition.emptyHelp');
    find(root, '[data-filter=Draft]').click();
    await settle(fixture);
    expect(text(root.querySelector('.empty'))).toContain('requisition.noMatch');
    port.list.mockResolvedValue(problem('unavailable', 'service.unavailable') as never);
    click(root, 'common.search');
    await settle(fixture);
    expect(text(root.querySelector('[data-testid=problem-feedback]'))).toContain(
      'service.unavailable',
    );
  });
});

describe('RequisitionDetailPage', () => {
  it('shows the server total, lines and attachments, and only the allowed actions', async () => {
    const { root, port } = await render(RequisitionDetailPage);
    expect(text(root.querySelector('[data-testid=server-total]'))).toContain('1.800,00');
    expect(text(root)).toContain('Notebook 14');
    expect(text(root)).toContain('escopo.pdf');
    expect(action(root, 'common.edit')).toBeUndefined();
    expect(action(root, 'requisition.withdraw')).toBeDefined();
    expect(port.availability).not.toHaveBeenCalled();
  });

  it('attaches files one after the other, each against the version the previous one returned', async () => {
    const port = requisitionPort({ ...requisition, allowedActions: ['attach'] });
    const next = { ...requisition, version: 'v-next', allowedActions: ['attach' as const] };
    port.addAttachment.mockResolvedValueOnce(success(next));
    port.addAttachment.mockResolvedValueOnce(problem('version-mismatch', 'stale'));
    const { fixture, root } = await render(RequisitionDetailPage, port, ['files.upload']);
    chooseFiles(root, 'a.pdf', 'b.pdf');
    await settle(fixture);
    const calls = port.addAttachment.mock.calls;
    expect(calls.map((call) => call[1])).toEqual(['file-a.pdf', 'file-b.pdf']);
    expect(calls[1]![0].version).toBe('v-next');
    expect(text(find(root, '[data-testid=problem-feedback]'))).toContain('version-mismatch');
    expect(text(find(root, '.refused'))).toContain('b.pdf');
  });

  it('removes an attachment only while the draft can be edited', async () => {
    const port = requisitionPort({ ...requisition, allowedActions: ['edit'] });
    const { fixture, root } = await render(RequisitionDetailPage, port);
    click(root, 'attachments.remove');
    await settle(fixture);
    expect(port.removeAttachment).toHaveBeenCalledWith(expect.anything(), 'f1');
    TestBed.resetTestingModule();
    const readOnly = await render(RequisitionDetailPage);
    expect(action(readOnly.root, 'attachments.remove')).toBeUndefined();
  });

  it('warns about a missing allocation only for budget readers', async () => {
    const { root, port } = await render(RequisitionDetailPage, undefined, ['budget.read']);
    expect(port.availability).toHaveBeenCalledWith('r1');
    expect(text(root)).toContain('budget.noOpenAllocation');
  });

  it('links the awarded supplier, the RFQ and the purchase order', async () => {
    const current: Requisition = {
      ...requisition,
      status: 'Ordered',
      activeRfqId: 'rfq1',
      awardedSupplierName: 'Fornecedor B',
      purchaseOrderId: 'po1',
      sourceRequisitionId: 'r0',
    };
    const { root } = await render(RequisitionDetailPage, requisitionPort(current), [
      'sourcing.quotes.read',
      'reports.request',
    ]);
    expect(text(root.querySelector('[data-testid=awarded-supplier]'))).toContain('Fornecedor B');
    const hrefs = [...root.querySelectorAll('a')].map((link) => link.getAttribute('href'));
    expect(hrefs).toEqual(
      expect.arrayContaining([
        '/sourcing/rfq1',
        '/purchasing/orders/po1',
        '/requisitions/r0',
        '/reports?type=RequisitionPdf&requisitionId=r1',
      ]),
    );
  });

  it('shows the latest closing reason from the timeline (REQ-008)', async () => {
    const { root } = await render(
      RequisitionDetailPage,
      requisitionPort({ ...requisition, status: 'Cancelled', allowedActions: ['copy'] }, [
        { kind: 'state', at: '2026-12-01T12:00:00Z', from: 'Draft', to: 'Submitted' },
        {
          kind: 'state',
          at: '2026-12-02T12:00:00Z',
          actorId: 'u1',
          actorName: 'Ana Demo',
          from: 'Submitted',
          to: 'Cancelled',
          reason: 'Compra duplicada',
        },
      ]),
    );
    expect(text(root.querySelector('[data-testid=closing-reason]'))).toContain('Compra duplicada');
    expect(text(root.querySelector('.timeline'))).toContain('Ana Demo');
  });

  it('withdraws after a confirmation without reason and reloads', async () => {
    const { fixture, root, port } = await render(RequisitionDetailPage);
    click(root, 'requisition.withdraw');
    await settle(fixture);
    const dialog = find(root, '[role=dialog]');
    expect(dialog.querySelector('#action-reason')).toBeNull();
    click(dialog, 'requisition.withdraw');
    await settle(fixture);
    expect(port.withdraw).toHaveBeenCalledWith(requisition);
    expect(port.get).toHaveBeenCalledTimes(2);
  });

  it('cancels with a reason and shows a stale version', async () => {
    const { fixture, root, port } = await render(RequisitionDetailPage);
    port.cancel.mockResolvedValueOnce(problem('version-mismatch', 'version.mismatch') as never);
    click(root, 'requisition.cancel');
    await settle(fixture);
    const dialog = find(root, '[role=dialog]');
    type(dialog, '#action-reason', 'Compra duplicada');
    await settle(fixture);
    click(dialog, 'requisition.cancel');
    await settle(fixture);
    expect(port.cancel).toHaveBeenCalledWith(requisition, 'Compra duplicada');
    expect(root.querySelector('[data-testid=problem-feedback]')).not.toBeNull();
    expect(port.get).toHaveBeenCalledTimes(1);
  });

  it('opens the editor of the copy (REQ-012)', async () => {
    const { fixture, root, navigate } = await render(RequisitionDetailPage);
    click(root, 'requisition.copy');
    await settle(fixture);
    expect(navigate).toHaveBeenCalledWith(['/requisitions', 'r2', 'edit']);
  });
});
