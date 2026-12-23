import { TestBed } from '@angular/core/testing';
import { success } from '@application/common/result';
import type { RequisitionQuery } from '@application/procurement/procurement';
import {
  APPROVAL_PORT,
  BUDGET_PORT,
  MASTER_DATA_PORT,
  PURCHASING_PORT,
  REQUISITION_PORT,
  SOURCING_PORT,
} from '../state/ports';
import {
  click,
  page,
  problem,
  provideTestRoute,
  provideTestSession,
  provideTestTransloco,
  settle,
  text,
} from '../testing/presentation-test-kit';
import { DashboardPage } from './dashboard.page';
import { StatusPage } from './status.page';

const brl = (amount: string) => ({ amount, currency: 'BRL' });
const requisition = {
  id: 'r1',
  number: 'REQ-1',
  costCenter: { id: 'c1', code: 'CC', name: 'Suporte' },
  neededBy: '2027-03-10',
  estimatedTotal: brl('1840.75'),
  status: 'Draft',
};
const COUNTS: Record<string, number> = { Draft: 4, Submitted: 6, Ordered: 1 };

function fakes() {
  return {
    approvals: {
      inbox: vi.fn(async () =>
        page([
          {
            id: 'a1',
            requisitionNumber: 'REQ-9',
            amount: brl('99900.00'),
            dueAt: '2020-01-02T15:00:00Z',
          },
        ]),
      ),
    },
    requisitions: {
      list: vi.fn(async (query: RequisitionQuery) =>
        query.pageSize === 1
          ? success({ ...page([requisition]), items: [], totalItems: COUNTS[query.status!] ?? 0 })
          : success(page([requisition])),
      ),
    },
    budgets: {
      listPeriods: vi.fn(async () =>
        success(
          page([
            {
              id: 'p1',
              code: 'FY',
              status: 'Open',
              startDate: '2000-01-01',
              endDate: '2999-12-31',
            },
          ]),
        ),
      ),
      listAllocations: vi.fn(async () =>
        success(
          page([
            {
              id: 'b1',
              costCenterId: 'c1',
              status: 'Active',
              amount: brl('100.00'),
              available: brl('0.10'),
            },
            {
              id: 'b2',
              costCenterId: 'c2',
              status: 'Closed',
              amount: brl('100.00'),
              available: brl('1.00'),
            },
            {
              id: 'b3',
              costCenterId: 'c2',
              status: 'Active',
              amount: brl('100.00'),
              available: brl('62.00'),
            },
          ]),
        ),
      ),
    },
  };
}

async function render(permissions: readonly string[], ports = fakes()) {
  TestBed.configureTestingModule({
    imports: [DashboardPage],
    providers: [
      ...provideTestTransloco('pt-BR'),
      ...provideTestRoute(),
      ...provideTestSession(permissions, { displayName: 'Ana Demo' }),
      {
        provide: APPROVAL_PORT,
        useValue: { inbox: async () => success(await ports.approvals.inbox()) },
      },
      { provide: REQUISITION_PORT, useValue: ports.requisitions },
      { provide: BUDGET_PORT, useValue: ports.budgets },
      { provide: SOURCING_PORT, useValue: { list: async () => success(page([])) } },
      { provide: PURCHASING_PORT, useValue: { list: async () => success(page([])) } },
      {
        provide: MASTER_DATA_PORT,
        useValue: {
          list: async () =>
            success(
              page([
                { id: 'c1', name: 'Operações' },
                { id: 'c2', name: 'Marketing' },
              ]),
            ),
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(DashboardPage);
  await settle(fixture);
  return { fixture, ports, root: fixture.nativeElement as HTMLElement };
}

describe('DashboardPage', () => {
  it('puts the most urgent task first and the rest of the queue after it', async () => {
    const { root } = await render(['approvals.decide', 'requisitions.create']);
    const hero = root.querySelector('.hero');
    expect(text(hero)).toContain('Atrasado desde 02/01/2020');
    expect(text(hero)).toContain('Aprovar a escolha do fornecedor');
    expect(text(hero)).toContain('99.900,00');
    expect(hero?.querySelector('a')?.getAttribute('href')).toBe('/approvals/a1');
    expect(hero?.querySelector('a')?.getAttribute('aria-label')).toBe('Decidir: REQ-9');

    const rows = [...root.querySelectorAll('.work li')];
    expect(rows).toHaveLength(1);
    expect(text(rows[0])).toContain('Concluir o rascunho');
    expect(text(rows[0])).toContain('REQ-1 · Suporte');
    expect(text(rows[0])).toContain('Sem prazo');
    expect(root.querySelector('.head a')?.getAttribute('href')).toBe('/requisitions/new');
    expect(root.querySelector('.cards')).toBeNull();
  });

  it('shows the server counts of requisitions in progress and the recent ones', async () => {
    const { root, ports } = await render(['requisitions.create']);
    expect(text(root.querySelector('#progress-title'))).toBe('11 requisições em andamento');
    expect([...root.querySelectorAll('.counts dd')].map((node) => text(node))).toEqual([
      '4',
      '6',
      '0',
      '0',
      '0',
      '1',
    ]);
    expect(root.querySelectorAll('.bar span')).toHaveLength(3);
    expect(text(root.querySelector('tbody tr'))).toContain('REQ-1');
    expect(ports.requisitions.list.mock.calls.every(([query]) => query.scope === 'mine')).toBe(
      true,
    );
    expect(ports.budgets.listPeriods).not.toHaveBeenCalled();
  });

  it('shows the budget used by active allocations without rounding up to a full budget', async () => {
    const { root, ports } = await render(['budget.read']);
    const rows = [...root.querySelectorAll('.budgets li')].map((row) => text(row));
    expect(rows).toHaveLength(2);
    expect(rows[0]).toContain('99%');
    expect(rows[0]).toContain('Operações');
    expect(rows[0]).toContain('Quase no limite');
    expect(rows[1]).toContain('38%');
    expect(rows[1]).not.toContain('Quase no limite');
    expect(ports.budgets.listAllocations).toHaveBeenCalledWith(
      expect.objectContaining({ fiscalPeriodId: 'p1', sort: 'available' }),
    );
  });

  it('says when nothing is waiting', async () => {
    const ports = fakes();
    ports.approvals.inbox.mockResolvedValue(page([]));
    const { root } = await render(['approvals.decide'], ports);
    expect(text(root.querySelector('.hero'))).toContain('Tudo em dia');
    expect(root.querySelector('.work')).toBeNull();
  });

  it('reports a failed panel, hides incomplete counts and recovers on retry', async () => {
    const ports = fakes();
    const answer = ports.requisitions.list.getMockImplementation()!;
    ports.requisitions.list.mockImplementation(async (query) =>
      query.status === 'Submitted' ? (problem('unavailable', 'x') as never) : answer(query),
    );
    const { root, fixture } = await render(['requisitions.create'], ports);
    expect(text(root.querySelector('[role=alert]'))).toContain('Parte do painel não carregou.');
    expect(root.querySelector('#progress-title')).toBeNull();
    expect(root.querySelector('tbody tr')).not.toBeNull();

    ports.requisitions.list.mockImplementation(answer);
    click(root, 'Tentar de novo');
    await settle(fixture);
    expect(root.querySelector('[role=alert]')).toBeNull();
    expect(root.querySelector('#progress-title')).not.toBeNull();
  });

  it('offers shortcuts to users without a work queue, and nothing they may not open', async () => {
    const { root } = await render(['organization.read', 'audit.read']);
    expect(
      [...root.querySelectorAll('a.shortcut')].map((card) => card.getAttribute('href')),
    ).toEqual(['/organization/departments', '/audit']);
    expect(root.querySelector('.queue')).toBeNull();
    expect(root.querySelector('.head a')).toBeNull();
  });
});

describe('StatusPage', () => {
  it('shows the copy selected by the route and a way back', async () => {
    TestBed.configureTestingModule({
      imports: [StatusPage],
      providers: [...provideTestTransloco(), ...provideTestRoute({}, { key: 'status.forbidden' })],
    });
    const fixture = TestBed.createComponent(StatusPage);
    await settle(fixture);
    const root = fixture.nativeElement as HTMLElement;
    expect(text(root.querySelector('h1'))).toBe('status.forbidden.title');
    expect(root.querySelector('a')?.getAttribute('href')).toBe('/');
  });
});
