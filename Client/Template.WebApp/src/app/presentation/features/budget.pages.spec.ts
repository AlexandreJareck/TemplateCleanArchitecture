import type { Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { success } from '@application/common/result';
import type { MasterDataPort } from '@application/master-data/master-data';
import type {
  BudgetAllocation,
  BudgetPort,
  BudgetReservation,
  FiscalPeriod,
} from '@application/procurement/procurement';
import { BUDGET_PORT, MASTER_DATA_PORT } from '../state/ports';
import {
  action,
  click,
  find,
  page,
  problem,
  provideTestRoute,
  provideTestSession,
  provideTestTransloco,
  settle,
  submit,
  text,
  type,
} from '../testing/presentation-test-kit';
import { BudgetAllocationDetailPage } from './budget-allocation-detail.page';
import { BudgetAllocationsPage } from './budget-allocations.page';
import { BudgetPeriodsPage } from './budget-periods.page';

const period = (id: string, status: FiscalPeriod['status']): FiscalPeriod => ({
  id,
  code: id.toUpperCase(),
  name: `Period ${id}`,
  startDate: '2026-01-01',
  endDate: '2026-12-31',
  status,
  version: '3',
});

const brl = (amount: string) => ({ amount, currency: 'BRL' });

const allocation: BudgetAllocation = {
  id: 'a1',
  fiscalPeriodId: 'fy26',
  costCenterId: 'cc1',
  currency: 'BRL',
  amount: brl('1000.00'),
  reserved: brl('300.00'),
  committed: brl('200.00'),
  available: brl('500.00'),
  status: 'Active',
  version: '4',
  amountHistory: [
    {
      sequence: 1,
      previousAmount: brl('0.00'),
      newAmount: brl('1000.00'),
      reason: 'Initial budget',
      at: '2026-01-02T12:00:00Z',
    },
  ],
};

const reservation: BudgetReservation = {
  id: 'r1',
  requisitionId: '12345678-0000-0000-0000-000000000000',
  requisitionRevision: 2,
  amount: brl('300.00'),
  status: 'Released',
  releaseReason: 'Withdrawn',
  createdAt: '2026-02-01T12:00:00Z',
};

function budgetPort() {
  return {
    listPeriods: vi.fn(async () =>
      success(page([period('fy25', 'Closed'), period('fy26', 'Open'), period('fy27', 'Planned')])),
    ),
    createPeriod: vi.fn(async () => success(period('fy28', 'Planned'))),
    changePeriodStatus: vi.fn(async () => success(period('fy27', 'Open'))),
    listAllocations: vi.fn(async () => success(page([allocation]))),
    getAllocation: vi.fn(async () => success(allocation)),
    createAllocation: vi.fn(async () => success(allocation)),
    changeAllocationAmount: vi.fn(async () =>
      success({ ...allocation, amount: brl('2500.50'), available: brl('2000.50') }),
    ),
    closeAllocation: vi.fn(async () => success({ ...allocation, status: 'Closed' as const })),
    listReservations: vi.fn(async () => success(page([reservation]))),
  };
}

async function render<T>(component: Type<T>, permissions: readonly string[], port = budgetPort()) {
  const masterData = {
    list: async () =>
      success(page([{ id: 'cc1', code: 'TEC', name: 'Tecnologia', active: true, version: '1' }])),
  } as unknown as MasterDataPort;
  TestBed.configureTestingModule({
    imports: [component],
    providers: [
      ...provideTestTransloco(),
      ...provideTestRoute({ id: 'a1' }),
      ...provideTestSession(permissions),
      { provide: BUDGET_PORT, useValue: port as unknown as BudgetPort },
      { provide: MASTER_DATA_PORT, useValue: masterData },
    ],
  });
  const fixture = TestBed.createComponent(component);
  await settle(fixture);
  return { fixture, port, root: fixture.nativeElement as HTMLElement };
}

const row = (root: HTMLElement, content: string) =>
  [...root.querySelectorAll<HTMLElement>('tbody tr')].find((item) => text(item).includes(content))!;

describe('BudgetPeriodsPage (BUD-001, BUD-011)', () => {
  it('is read-only without budget.periods.manage', async () => {
    const { root } = await render(BudgetPeriodsPage, ['budget.read']);
    expect(root.querySelectorAll('tbody tr')).toHaveLength(3);
    expect(root.querySelector('tbody button')).toBeNull();
    expect(root.querySelector('form')).toBeNull();
  });

  it('offers the transition of each state and changes it only after the confirmation', async () => {
    const { fixture, root, port } = await render(BudgetPeriodsPage, ['budget.periods.manage']);
    expect(row(root, 'FY25').querySelector('button')).toBeNull();
    expect(action(row(root, 'FY26'), 'budget.close')).toBeDefined();
    click(row(root, 'FY27'), 'budget.open');
    await settle(fixture);
    expect(port.changePeriodStatus).not.toHaveBeenCalled();
    const dialog = find(root, '[role=dialog]');
    expect(dialog.querySelector('#action-reason')).toBeNull();

    click(dialog, 'common.confirm');
    await settle(fixture);
    expect(port.changePeriodStatus).toHaveBeenCalledWith(
      expect.objectContaining({ id: 'fy27', version: '3' }),
      'open',
    );
    expect(port.listPeriods).toHaveBeenCalledTimes(2);
    expect(root.querySelector('[role=dialog]')).toBeNull();
  });

  it('shows the rejection of a close with open reservations', async () => {
    const port = budgetPort();
    const { fixture, root } = await render(BudgetPeriodsPage, ['budget.periods.manage'], {
      ...port,
      changePeriodStatus: vi.fn(async () =>
        problem('business-rule', 'budget.period-has-open-reservations'),
      ) as never,
    });
    click(row(root, 'FY26'), 'budget.close');
    await settle(fixture);
    click(find(root, '[role=dialog]'), 'common.confirm');
    await settle(fixture);
    expect(text(root.querySelector('[data-testid=problem-feedback]'))).toContain(
      'budget.period-has-open-reservations',
    );
  });

  it('creates a period in the drawer, closes it and opens it empty again', async () => {
    const { fixture, root, port } = await render(BudgetPeriodsPage, ['budget.periods.manage']);
    expect(root.querySelector('form')).toBeNull();
    click(root, 'budget.newPeriod');
    await settle(fixture);
    submit(root);
    expect(port.createPeriod).not.toHaveBeenCalled();
    const inputs = root.querySelectorAll<HTMLInputElement>('form input');
    ['FY28', 'Fiscal 2028', '2028-01-01', '2028-12-31'].forEach((value, index) => {
      inputs[index]!.value = value;
      inputs[index]!.dispatchEvent(new Event('input', { bubbles: true }));
    });
    await settle(fixture);
    submit(root);
    await settle(fixture);
    expect(port.createPeriod).toHaveBeenCalledWith({
      code: 'FY28',
      name: 'Fiscal 2028',
      startDate: '2028-01-01',
      endDate: '2028-12-31',
    });
    expect(root.querySelector('form')).toBeNull();
    click(root, 'budget.newPeriod');
    await settle(fixture);
    expect(root.querySelector<HTMLInputElement>('form input')!.value).toBe('');
  });
});

describe('BudgetAllocationsPage (BUD-002, CALC-003)', () => {
  it('labels rows with the period and cost center and filters by period on the server', async () => {
    const { fixture, root, port } = await render(BudgetAllocationsPage, ['budget.read']);
    const first = text(root.querySelector('tbody tr'));
    expect(first).toContain('FY26');
    expect(first).toContain('TEC — Tecnologia');
    expect(root.querySelector('form')).toBeNull();

    type(root, '#periodFilter', 'fy26');
    await settle(fixture);
    expect(port.listAllocations).toHaveBeenLastCalledWith({
      page: 1,
      pageSize: 100,
      fiscalPeriodId: 'fy26',
    });
  });

  it('creates an allocation and never offers a closed period', async () => {
    const { fixture, root, port } = await render(BudgetAllocationsPage, [
      'budget.allocations.manage',
    ]);
    click(root, 'budget.newAllocation');
    await settle(fixture);
    const selects = root.querySelectorAll<HTMLSelectElement>('form select');
    expect([...selects[0]!.options].map((option) => option.value)).toEqual(['', 'fy26', 'fy27']);
    fixture.componentInstance.model.set({
      fiscalPeriodId: 'fy26',
      costCenterId: 'cc1',
      currency: 'USD',
      amount: '2500.50',
    });
    await settle(fixture);
    submit(root);
    await settle(fixture);
    expect(port.createAllocation).toHaveBeenCalledWith({
      fiscalPeriodId: 'fy26',
      costCenterId: 'cc1',
      currency: 'USD',
      amount: '2500.50',
    });
    expect(port.listAllocations).toHaveBeenCalledTimes(2);
    expect(root.querySelector('form')).toBeNull();
  });

  it('keeps the drawer and the typed values when the server refuses the allocation', async () => {
    const { fixture, root } = await render(BudgetAllocationsPage, ['budget.allocations.manage'], {
      ...budgetPort(),
      createAllocation: vi.fn(async () => problem('conflict', 'budget.duplicate')) as never,
    });
    click(root, 'budget.newAllocation');
    await settle(fixture);
    fixture.componentInstance.model.set({
      fiscalPeriodId: 'fy26',
      costCenterId: 'cc1',
      currency: 'BRL',
      amount: '10.00',
    });
    await settle(fixture);
    submit(root);
    await settle(fixture);
    expect(root.querySelectorAll('[data-testid=problem-feedback]')).toHaveLength(1);
    expect(text(find(root, '[role=dialog]'))).toContain('budget.duplicate');
    expect(fixture.componentInstance.model().amount).toBe('10.00');
  });
});

describe('BudgetAllocationDetailPage (BUD-003, BUD-011)', () => {
  it('shows server totals, history and reservations without the form for readers', async () => {
    const { root } = await render(BudgetAllocationDetailPage, ['budget.read']);
    expect(text(root.querySelector('[data-testid=allocation-available]'))).toContain('500,00');
    expect(text(root.querySelector('.timeline'))).toContain('Initial budget');
    expect(text(root.querySelector('tbody'))).toContain('Withdrawn');
    expect(root.querySelector('#allocationAmount')).toBeNull();
  });

  it('previews the typed amount, rejects a localized one and saves with the reason', async () => {
    const { fixture, root, port } = await render(BudgetAllocationDetailPage, [
      'budget.allocations.manage',
    ]);
    type(root, '#allocationAmount', '2.500,50');
    await settle(fixture);
    expect(find(root, '#allocationAmount').getAttribute('aria-invalid')).toBe('true');
    expect(root.querySelector('[data-testid=amount-preview]')).toBeNull();

    type(root, '#allocationAmount', '2500.50');
    fixture.componentInstance.model.update((value) => ({ ...value, reason: 'Annual review' }));
    await settle(fixture);
    expect(text(root.querySelector('[data-testid=amount-preview]'))).toContain('2.500,50');
    submit(root);
    await settle(fixture);
    expect(port.changeAllocationAmount).toHaveBeenCalledWith(
      allocation,
      '2500.50',
      'Annual review',
    );
    expect(text(root.querySelector('[data-testid=allocation-available]'))).toContain('2.000,50');
    expect(fixture.componentInstance.model().reason).toBe('');
  });

  it('closes with a reason and removes the change form', async () => {
    const { fixture, root, port } = await render(BudgetAllocationDetailPage, [
      'budget.allocations.manage',
    ]);
    click(root, 'budget.close');
    await settle(fixture);
    const dialog = find(root, '[role=dialog]');
    type(dialog, '#action-reason', 'Cost center merged');
    await settle(fixture);
    click(dialog, 'budget.close');
    await settle(fixture);
    expect(port.closeAllocation).toHaveBeenCalledWith(allocation, 'Cost center merged');
    expect(root.querySelector('#allocationAmount')).toBeNull();
  });

  it('shows a load failure instead of an empty detail', async () => {
    const { root } = await render(BudgetAllocationDetailPage, [], {
      ...budgetPort(),
      getAllocation: vi.fn(async () => problem('not-found', 'resource.not-found')) as never,
    });
    expect(text(root.querySelector('[data-testid=problem-feedback]'))).toContain(
      'resource.not-found',
    );
    expect(root.querySelector('#allocation-summary')).toBeNull();
  });
});
