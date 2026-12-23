import type { Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type {
  ApprovalInstance,
  ApprovalPort,
  ApprovalSummary,
} from '@application/approvals/approvals';
import { success } from '@application/common/result';
import { APPROVAL_PORT } from '../state/ports';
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
import { ApprovalDetailPage } from './approval-detail.page';
import { ApprovalsInboxPage } from './approvals-inbox.page';

const REASON = 'Preço acima do praticado no mercado';
const brl = (amount: string) => ({ amount, currency: 'BRL' });
const hours = (count: number) => new Date(Date.now() + count * 3_600_000).toISOString();

const summary = (id: string, extra: Partial<ApprovalSummary> = {}): ApprovalSummary => ({
  id,
  version: '1',
  status: 'Pending',
  requisitionId: `req-${id}`,
  requisitionNumber: `REQ-${id}`,
  amount: brl('16200.00'),
  currentLevel: 1,
  finalLevel: 2,
  startedAt: '2026-12-01T12:00:00Z',
  escalated: false,
  ...extra,
});

const instance: ApprovalInstance = {
  id: 'ap1',
  version: '5',
  status: 'Pending',
  requisitionId: 'req1',
  requisitionNumber: 'REQ-2026-000001',
  requesterName: 'Ana Demo',
  amount: brl('16200.00'),
  requisitionAmount: brl('16200.00'),
  policy: 'v1',
  currentLevel: 2,
  finalLevel: 2,
  nextAction: 'Decide',
  startedAt: '2026-12-01T12:00:00Z',
  steps: [
    {
      level: 1,
      resolver: 'CostCenterManager',
      status: 'Approved',
      assigneeName: 'Gestor Demo',
      escalationCount: 0,
      decidedByName: 'Gestor Demo',
      decidedAt: '2026-12-02T12:00:00Z',
      reason: 'Dentro do plano',
    },
    {
      level: 2,
      resolver: 'DepartmentHead',
      status: 'Pending',
      assigneeRole: 'Approver',
      dueAt: hours(-1),
      escalationCount: 1,
    },
  ],
  award: {
    rfqId: 'rfq1',
    rfqNumber: 'RFQ-1',
    supplierName: 'Fornecedor B',
    rank: 2,
    awarded: brl('16200.00'),
    normalized: brl('16200.00'),
    justification: 'Prazo menor',
    waivers: ['NonLeadingSelection'],
    comparison: [
      {
        supplierId: 's1',
        supplierName: 'Fornecedor A',
        valid: false,
        quoted: brl('100.00'),
        deliveryDays: 9,
        awarded: false,
      },
      {
        supplierId: 's2',
        supplierName: 'Fornecedor B',
        rank: 2,
        valid: true,
        quoted: brl('16200.00'),
        normalized: brl('16200.00'),
        deliveryDays: 5,
        awarded: true,
      },
    ],
  },
  allowedActions: ['approve', 'reject', 'delegate', 'cancel'],
};

function approvalPort(current = instance) {
  return {
    inbox: vi.fn(async () =>
      success(
        page([
          summary('late', { dueAt: hours(-2), escalated: true, assigneeRole: 'Approver' }),
          summary('soon', { dueAt: hours(3) }),
          summary('calm', { dueAt: hours(72) }),
        ]),
      ),
    ),
    get: vi.fn(async () => success(current)),
    history: vi.fn(async () =>
      success([{ sequence: 1, action: 'started', at: '2026-12-01T12:00:00Z' }]),
    ),
    decide: vi.fn(async () =>
      success<ApprovalInstance>({ ...current, status: 'Approved', allowedActions: [] }),
    ),
    delegates: vi.fn(async () =>
      success(
        page([
          { userId: 'u2', userName: 'bia', displayName: 'Bia Demo', eligible: true },
          { userId: 'u3', userName: 'caio', eligible: false, ineligibleReason: 'requester' },
        ]),
      ),
    ),
    delegate: vi.fn(async () => success(current)),
    cancel: vi.fn(async () =>
      success<ApprovalInstance>({ ...current, status: 'Cancelled', allowedActions: [] }),
    ),
  };
}

async function render<T>(component: Type<T>, port = approvalPort()) {
  TestBed.configureTestingModule({
    imports: [component],
    providers: [
      ...provideTestTransloco(),
      ...provideTestRoute({ id: 'ap1' }),
      ...provideTestSession(['approvals.read']),
      { provide: APPROVAL_PORT, useValue: port as unknown as ApprovalPort },
    ],
  });
  const fixture = TestBed.createComponent(component);
  await settle(fixture);
  return { fixture, port, root: fixture.nativeElement as HTMLElement };
}

describe('ApprovalsInboxPage', () => {
  it('lists pending steps and flags only the overdue and due-soon ones', async () => {
    const { root, port } = await render(ApprovalsInboxPage);
    expect(port.inbox).toHaveBeenCalledWith({
      page: 1,
      pageSize: 50,
      status: 'Pending',
      escalated: undefined,
    });
    const label = (id: string) => text(root.querySelector(`[data-approval=${id}]`));
    expect(label('late')).toContain('approvals.due.overdue');
    expect(label('late')).toContain('approvals.escalated');
    expect(label('soon')).toContain('approvals.due.due-soon');
    expect(label('soon')).toContain('approvals.assignedToMe');
    expect(label('calm')).not.toContain('approvals.due.');
  });

  it('asks the server for escalated steps only', async () => {
    const { fixture, root, port } = await render(ApprovalsInboxPage);
    find(root, '[data-filter=escalated]').click();
    await settle(fixture);
    expect(port.inbox).toHaveBeenLastCalledWith(
      expect.objectContaining({ pageSize: 50, escalated: true }),
    );
  });

  it('shows a failure', async () => {
    const { root } = await render(ApprovalsInboxPage, {
      ...approvalPort(),
      inbox: vi.fn(async () => problem('unavailable', 'service.unavailable')) as never,
    });
    expect(text(root.querySelector('[data-testid=problem-feedback]'))).toContain(
      'service.unavailable',
    );
  });
});

describe('ApprovalDetailPage (APR-002..015)', () => {
  it('shows the frozen award, the current step and the history', async () => {
    const { root } = await render(ApprovalDetailPage);
    expect(text(root.querySelector('[data-awarded=true]'))).toContain('Fornecedor B');
    expect(text(root.querySelector('[data-awarded=false]'))).toContain('approvals.invalidQuote');
    expect(find(root, '[data-step="2"]').getAttribute('aria-current')).toBe('step');
    expect(find(root, '[data-step="1"]').hasAttribute('aria-current')).toBe(false);
    expect(text(root.querySelector('[data-step="2"]'))).toContain('approvals.due.overdue');
    expect(text(root)).toContain('requisition.systemActor');
  });

  it('offers no decision when the server allows none', async () => {
    const { root } = await render(
      ApprovalDetailPage,
      approvalPort({ ...instance, allowedActions: [] }),
    );
    expect(root.querySelector('#approval-actions')).toBeNull();
  });

  it('approves without a comment and announces the new status', async () => {
    const { fixture, root, port } = await render(ApprovalDetailPage);
    click(root, 'approvals.approve');
    await settle(fixture);
    submit(root);
    await settle(fixture);
    expect(port.decide).toHaveBeenCalledWith(instance, 'Approved', undefined);
    expect(text(root.querySelector('[role=status]'))).toBe('approvals.announce');
    expect(root.querySelector('#approval-actions')).toBeNull();
  });

  it('requires a 10-character reason to reject (APR-009)', async () => {
    const { fixture, root, port } = await render(ApprovalDetailPage);
    click(root, 'approvals.reject');
    await settle(fixture);
    type(root, '#approvalReason', 'curto');
    submit(root);
    await settle(fixture);
    expect(root.querySelector('#approvalReasonError')).not.toBeNull();
    expect(find(root, '#approvalReason').getAttribute('aria-invalid')).toBe('true');
    expect(port.decide).not.toHaveBeenCalled();

    type(root, '#approvalReason', REASON);
    submit(root);
    await settle(fixture);
    expect(port.decide).toHaveBeenCalledWith(instance, 'Rejected', REASON);
  });

  it('delegates only to an eligible user (APR-010)', async () => {
    const { fixture, root, port } = await render(ApprovalDetailPage);
    click(root, 'approvals.delegate');
    await settle(fixture);
    const options = [...find<HTMLSelectElement>(root, '#delegateUser').options];
    expect(options.map((option) => option.disabled)).toEqual([false, false, true]);
    type(root, '#approvalReason', REASON);
    submit(root);
    await settle(fixture);
    expect(port.delegate).not.toHaveBeenCalled();

    type(root, '#delegateUser', 'u2');
    submit(root);
    await settle(fixture);
    expect(port.delegate).toHaveBeenCalledWith(instance, 'u2', REASON);
  });

  it('cancels with a reason', async () => {
    const { fixture, root, port } = await render(ApprovalDetailPage);
    click(root, 'approvals.cancel');
    await settle(fixture);
    type(root, '#approvalReason', REASON);
    submit(root);
    await settle(fixture);
    expect(port.cancel).toHaveBeenCalledWith(instance, REASON);
  });

  it('reloads instead of retrying when someone else already decided', async () => {
    const port = approvalPort();
    const { fixture, root } = await render(ApprovalDetailPage, {
      ...port,
      decide: vi.fn(async () => problem('conflict', 'approval.step-already-decided')) as never,
    });
    click(root, 'approvals.approve');
    await settle(fixture);
    submit(root);
    await settle(fixture);
    expect(port.get).toHaveBeenCalledTimes(2);
    const alerts = text(root);
    expect(alerts).toContain('approvals.stale');
    expect(alerts).toContain('approvals.problems.step-already-decided');
    expect(root.querySelector('#approvalReason')).toBeNull();
    expect(action(root, 'approvals.approve')).toBeDefined();
  });
});
