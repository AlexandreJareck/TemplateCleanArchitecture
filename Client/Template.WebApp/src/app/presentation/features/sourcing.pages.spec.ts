import type { Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { success } from '@application/common/result';
import type { FilePort } from '@application/files/files';
import type { MasterDataPort } from '@application/master-data/master-data';
import type { RequisitionPort } from '@application/procurement/procurement';
import type {
  Comparison,
  ComparisonEntry,
  Rfq,
  RfqAction,
  SourcingPort,
  SupplierDelivery,
} from '@application/sourcing/sourcing';
import { MASTER_DATA_PORT, REQUISITION_PORT, SOURCING_PORT } from '../state/ports';
import {
  action,
  chooseFiles,
  click,
  find,
  page,
  problem,
  provideTestFiles,
  provideTestRoute,
  provideTestSession,
  provideTestTransloco,
  settle,
  submit,
  text,
  type,
} from '../testing/presentation-test-kit';
import { RfqDetailPage } from './rfq-detail.page';
import { SourcingPage } from './sourcing.page';

const brl = (amount: string) => ({ amount, currency: 'BRL' });

const entry = (id: string, rank: number | undefined): ComparisonEntry => ({
  quoteId: `q-${id}`,
  quoteRevisionId: `rev-${id}`,
  supplierId: id,
  supplierLegalName: `Fornecedor ${id}`,
  revisionNumber: 1,
  rawTotal: brl('900.00'),
  normalizedTotal: brl('900.00'),
  deliveryDays: 5,
  receivedAt: '2026-12-02T12:00:00Z',
  validUntil: '2027-01-31',
  coveredLines: 1,
  totalLines: 1,
  isValid: rank !== undefined,
  invalidReasons: rank === undefined ? ['MissingRate'] : [],
  rank,
});

const comparison: Comparison = {
  sequence: 1,
  status: 'Incomplete',
  baseCurrency: 'BRL',
  closeLocalDate: '2026-12-05',
  validQuoteCount: 2,
  requiredValidQuotes: 3,
  warnings: ['MissingExchangeRate:USD'],
  missingRateCurrencies: ['USD'],
  recommendedQuoteRevisionId: 'rev-A',
  entries: [entry('A', 1), entry('B', 2), entry('C', undefined)],
};

const invitation = (id: string, isActive = true) => ({
  supplierId: id,
  supplierLegalName: `Fornecedor ${id}`,
  supplierTaxId: '11222333000181',
  supplierStatusAtInvitation: 'Active',
  invitedAt: '2026-12-01T12:00:00Z',
  isActive,
});

function rfq(allowedActions: readonly RfqAction[], extra: Partial<Rfq> = {}): Rfq {
  return {
    id: 'rfq1',
    number: 'RFQ-2026-000001',
    requisitionId: 'r1',
    requisitionNumber: 'REQ-1',
    roundNumber: 1,
    method: 'Competitive',
    status: 'Published',
    deadline: '2026-12-31T15:00:00Z',
    invitationCount: 2,
    version: '7',
    requisition: {
      id: 'r1',
      number: 'REQ-1',
      revision: 1,
      estimatedTotal: brl('1800.00'),
      neededBy: '2027-01-31',
    },
    policyVersion: 1,
    baseCurrency: 'BRL',
    aboveThreshold: true,
    requiredInvitations: 3,
    closedEarly: false,
    lines: [
      {
        lineNumber: 1,
        description: 'Notebook 14',
        categoryCode: 'TI',
        unitCode: 'UN',
        quantity: '2',
        estimatedUnitPrice: brl('900.00'),
      },
    ],
    invitations: [invitation('A'), invitation('B'), invitation('Z', false)],
    commercialDetailsVisible: true,
    quotes: [],
    awards: [],
    waivers: [],
    exchangeRates: [],
    allowedActions,
    ...extra,
  };
}

function sourcingPort(current: Rfq) {
  const answer = () => vi.fn(async () => success(current));
  return {
    list: vi.fn(async () => success(page([current]))),
    get: answer(),
    history: vi.fn(async () => success([])),
    deliveries: vi.fn(async () => success<readonly SupplierDelivery[]>([])),
    create: answer(),
    invite: answer(),
    removeInvitation: answer(),
    publish: answer(),
    extendDeadline: answer(),
    remind: answer(),
    enterQuote: answer(),
    reviseQuote: answer(),
    withdrawQuote: answer(),
    close: answer(),
    cancel: answer(),
    recordRate: answer(),
    award: answer(),
  };
}

async function render<T>(
  component: Type<T>,
  current: Rfq,
  permissions: readonly string[] = [],
  upload?: FilePort['upload'],
) {
  const port = sourcingPort(current);
  const requisitions = {
    list: vi.fn(async () =>
      success(
        page([
          {
            id: 'r1',
            number: 'REQ-1',
            costCenter: { id: 'cc1', code: 'TEC', name: 'Tecnologia' },
            estimatedTotal: brl('1800.00'),
            status: 'Submitted',
            revision: 1,
            createdAt: '2026-12-01T12:00:00Z',
            version: '1',
          },
        ]),
      ),
    ),
  };
  const supplier = (id: string, eligible: boolean) => ({
    id,
    legalName: `Fornecedor ${id}`,
    tradeName: '',
    taxId: '',
    status: 'Active',
    eligible,
    version: '1',
  });
  const masterData = {
    listSuppliers: async () =>
      success(page([supplier('A', true), supplier('D', true), supplier('E', false)])),
  } as unknown as MasterDataPort;
  TestBed.configureTestingModule({
    imports: [component],
    providers: [
      ...provideTestTransloco(),
      ...provideTestRoute({ id: 'rfq1' }),
      ...provideTestSession(permissions),
      provideTestFiles(upload),
      { provide: SOURCING_PORT, useValue: port as unknown as SourcingPort },
      { provide: REQUISITION_PORT, useValue: requisitions as unknown as RequisitionPort },
      { provide: MASTER_DATA_PORT, useValue: masterData },
    ],
  });
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const fixture = TestBed.createComponent(component);
  await settle(fixture);
  return { fixture, port, requisitions, navigate, root: fixture.nativeElement as HTMLElement };
}

const supplierButton = (root: HTMLElement, supplier: string, label: string) =>
  [...root.querySelectorAll<HTMLButtonElement>(`[data-supplier=${supplier}] button`)].find(
    (button) => text(button) === label,
  )!;

describe('SourcingPage (SRC-001)', () => {
  it('hides the buyer queue from readers', async () => {
    const { root, requisitions } = await render(SourcingPage, rfq([]), ['sourcing.quotes.read']);
    expect(root.querySelector('#queue-title')).toBeNull();
    expect(requisitions.list).not.toHaveBeenCalled();
    expect(text(root)).toContain('RFQ-2026-000001');
  });

  it('starts a round with the chosen method and opens it', async () => {
    const { fixture, root, port, navigate } = await render(SourcingPage, rfq([]), [
      'sourcing.rfqs.manage',
      'requisitions.read-all',
    ]);
    click(root, 'sourcing.startDirect');
    await settle(fixture);
    expect(port.create).toHaveBeenCalledWith('r1', 'Direct');
    expect(navigate).toHaveBeenCalledWith(['/sourcing', 'rfq1']);

    navigate.mockClear();
    port.create.mockResolvedValueOnce(problem('conflict', 'rfq.already-active') as never);
    click(root, 'sourcing.startCompetitive');
    await settle(fixture);
    expect(navigate).not.toHaveBeenCalled();
    expect(text(root.querySelector('[data-testid=problem-feedback]'))).toContain(
      'rfq.already-active',
    );
  });

  it('filters the rounds by status on the server and shows the count of each one', async () => {
    const { fixture, root, port } = await render(SourcingPage, rfq([]));
    expect(text(find(root, '[data-filter=Published] .count'))).toBe('1');
    find(root, '[data-filter=Closed]').click();
    await settle(fixture);
    expect(port.list).toHaveBeenLastCalledWith({ page: 1, pageSize: 50, status: 'Closed' });
    expect(find(root, '[data-filter=Closed]').getAttribute('aria-pressed')).toBe('true');
  });
});

describe('RfqDetailPage (SRC-003..022)', () => {
  it('invites only eligible suppliers that are not invited yet', async () => {
    const current = rfq(['invite', 'remove-invitation'], { status: 'Draft' });
    const { fixture, root, port } = await render(RfqDetailPage, current);
    const options = [...find<HTMLSelectElement>(root, '#inviteSupplier').options];
    expect(options.map((option) => option.value)).toEqual(['', 'D']);
    expect(action(root, 'sourcing.invite')!.disabled).toBe(true);
    type(root, '#inviteSupplier', 'D');
    await settle(fixture);
    click(root, 'sourcing.invite');
    await settle(fixture);
    expect(port.invite).toHaveBeenCalledWith(current, 'D');
    expect(fixture.componentInstance.inviteSupplier()).toBe('');
  });

  it('publishes with a UTC deadline and the waiver reason the server requires (SRC-006)', async () => {
    const current = rfq(['publish'], {
      status: 'Draft',
      requiredPublishWaiver: 'DirectPurchase',
    });
    const { fixture, root, port } = await render(RfqDetailPage, current);
    expect(action(root, 'sourcing.publish')!.disabled).toBe(true);
    type(root, '#deadline', '2027-01-10T12:00');
    type(root, '#waiverReason', 'Fornecedor exclusivo');
    await settle(fixture);
    click(root, 'sourcing.publish');
    await settle(fixture);
    expect(port.publish).toHaveBeenCalledWith(
      current,
      new Date('2027-01-10T12:00').toISOString(),
      'Fornecedor exclusivo',
    );
    expect(text(root)).toContain('sourcing.published');
  });

  it('enters a quote for an invited supplier with an advisory preview', async () => {
    const current = rfq(['enter-quote']);
    const { fixture, root, port } = await render(RfqDetailPage, current);
    expect(root.querySelector('#quote-form')).toBeNull();
    supplierButton(root, 'A', 'sourcing.enterQuote').click();
    await settle(fixture);
    expect(text(root.querySelector('[role=dialog] h2'))).toContain('Fornecedor A');
    type(root, '#price-1', '850.25');
    type(root, '#quoteCurrency', 'usd');
    type(root, '#deliveryDays', '7');
    await settle(fixture);
    expect(text(root.querySelector('[data-testid=quote-preview]'))).toContain('1700.50');
    submit(root, '#quote-form');
    await settle(fixture);
    expect(port.enterQuote).toHaveBeenCalledWith(
      current,
      expect.objectContaining({
        supplierId: 'A',
        currency: 'USD',
        deliveryDays: 7,
        lines: [{ rfqLineNumber: 1, quantityOffered: '2', unitPrice: '850.25' }],
      }),
    );
  });

  it('waits for the upload before saving, and closing the drawer cancels it', async () => {
    const upload = vi.fn(() => new Promise<never>(() => undefined));
    const { fixture, root, port } = await render(
      RfqDetailPage,
      rfq(['enter-quote']),
      ['files.upload'],
      upload,
    );
    const save = () => find<HTMLButtonElement>(root, '#quote-form button[type=submit]');
    supplierButton(root, 'A', 'sourcing.enterQuote').click();
    await settle(fixture);
    chooseFiles(find(root, '[role=dialog]'), 'proposta.pdf');
    await settle(fixture);
    expect(save().disabled).toBe(true);
    submit(root, '#quote-form');
    expect(port.enterQuote).not.toHaveBeenCalled();
    click(root, 'common.cancel');
    await settle(fixture);
    supplierButton(root, 'A', 'sourcing.enterQuote').click();
    await settle(fixture);
    expect(save().disabled).toBe(false);
  });

  it('shows who answered and offers a revision, never a second first quote (SRC-009)', async () => {
    const revision = {
      id: 'rev1',
      revisionNumber: 1,
      status: 'Withdrawn' as const,
      currency: 'BRL',
      lines: [],
      subtotal: brl('900.00'),
      freight: brl('0.00'),
      discount: brl('0.00'),
      taxesIncluded: brl('0.00'),
      total: brl('900.00'),
      validUntil: '2027-01-31',
      deliveryDays: 5,
      paymentTerms: '30 dias',
      source: 'Email' as const,
      receivedAt: '2026-12-02T12:00:00Z',
      enteredAt: '2026-12-02T12:00:00Z',
      attachments: [
        {
          id: 'a1',
          fileId: 'f1',
          fileName: 'proposta.pdf',
          mediaType: 'application/pdf',
          length: 9,
        },
        { id: 'a2', fileName: 'antiga.pdf', mediaType: 'application/pdf', length: 9 },
      ],
    };
    const current = rfq(['enter-quote', 'revise-quote', 'remind'], {
      quotes: [
        {
          id: 'q1',
          supplierId: 'A',
          supplierLegalName: 'Fornecedor A',
          latestStatus: 'Withdrawn',
          revisions: [revision],
        },
      ],
    });
    const { fixture, root, port } = await render(RfqDetailPage, current, ['files.upload']);
    expect(find(root, '[data-supplier=A]').dataset['state']).toBe('withdrawn');
    expect(find(root, '[data-supplier=B]').dataset['state']).toBe('waiting');
    expect(find(root, '[data-supplier=Z]').dataset['state']).toBe('removed');
    expect(supplierButton(root, 'A', 'sourcing.enterQuote')).toBeUndefined();
    supplierButton(root, 'A', 'sourcing.viewQuote').click();
    await settle(fixture);
    expect(text(find(root, '.quote'))).toContain('900,00');
    expect(text(find(root, '.quote'))).toContain('proposta.pdf');
    supplierButton(root, 'A', 'sourcing.revise').click();
    await settle(fixture);
    type(root, '#price-1', '800');
    chooseFiles(find(root, '[role=dialog]'), 'nova.pdf');
    await settle(fixture);
    submit(root, '#quote-form');
    await settle(fixture);
    expect(port.reviseQuote).toHaveBeenCalledWith(
      current,
      'q1',
      expect.objectContaining({ fileIds: ['f1', 'file-nova.pdf'] }),
    );
    expect(port.enterQuote).not.toHaveBeenCalled();
    expect(root.querySelector('[role=dialog]')).toBeNull();
  });

  it('marks the current step and counts the days to the deadline', async () => {
    const soon = new Date(Date.now() + 3 * 86_400_000).toISOString();
    const open = await render(RfqDetailPage, rfq([], { deadline: soon }));
    expect(text(open.root.querySelector('[aria-current=step] strong'))).toBe(
      'sourcing.steps.quotes',
    );
    expect(open.fixture.componentInstance.daysLeft()).toBe(3);
    TestBed.resetTestingModule();
    const past = await render(RfqDetailPage, rfq([], { deadline: '2020-01-01T12:00:00Z' }));
    expect(text(past.root.querySelector('.deadline-card h2'))).toBe('sourcing.deadlinePassed');
  });

  it('keeps the typed quote when the API rejects it', async () => {
    const { fixture, root, port } = await render(RfqDetailPage, rfq(['enter-quote']));
    port.enterQuote.mockResolvedValueOnce(problem('validation', 'validation.failed') as never);
    supplierButton(root, 'A', 'sourcing.enterQuote').click();
    await settle(fixture);
    type(root, '#price-1', '850.25');
    await settle(fixture);
    submit(root, '#quote-form');
    await settle(fixture);
    expect(find<HTMLInputElement>(root, '#price-1').value).toBe('850.25');
    expect(root.querySelector('[data-testid=problem-feedback]')).not.toBeNull();
  });

  it('hides commercial details the caller may not see (SRC-021)', async () => {
    const { root } = await render(RfqDetailPage, rfq([], { commercialDetailsVisible: false }));
    expect(text(root)).not.toContain('sourcing.supplierStates.waiting');
    expect(text(root.querySelector('.steps'))).toContain('sourcing.steps.restricted');
    expect(root.querySelector('[data-testid=comparison-table]')).toBeNull();
  });

  it('awards a ranked quote and asks for the waiver reasons the server demands (SRC-017/018)', async () => {
    const current = rfq(['award'], { status: 'Closed', comparison });
    const { fixture, root, port } = await render(RfqDetailPage, current);
    expect(text(root.querySelector('[data-testid=comparison-warning]'))).toContain('(USD)');
    expect(text(root.querySelector('[data-testid=comparison-table]'))).toContain(
      'sourcing.invalid.MissingRate',
    );
    const select = [...root.querySelectorAll('button')].filter(
      (button) => text(button) === 'sourcing.select',
    );
    expect(select).toHaveLength(2);
    port.award
      .mockResolvedValueOnce(problem('business-rule', 'award.insufficient-quotations') as never)
      .mockResolvedValueOnce(
        problem('business-rule', 'award.non-leading-requires-waiver') as never,
      );
    select[1]!.click();
    await settle(fixture);
    expect(root.querySelector('#insufficientReason')).toBeNull();
    click(root, 'sourcing.submitAward');
    await settle(fixture);
    type(root, '#insufficientReason', 'Mercado restrito');
    click(root, 'sourcing.submitAward');
    await settle(fixture);
    type(root, '#nonLeadingReason', 'Prazo de entrega menor');
    type(root, '#justification', 'Melhor prazo');
    click(root, 'sourcing.submitAward');
    await settle(fixture);
    expect(port.award).toHaveBeenLastCalledWith(current, {
      quoteRevisionId: 'rev-B',
      justification: 'Melhor prazo',
      insufficientQuotationsReason: 'Mercado restrito',
      nonLeadingReason: 'Prazo de entrega menor',
    });
    expect(root.querySelector('[role=dialog]')).toBeNull();
  });

  it('records a manual rate for the missing currency (SRC-013)', async () => {
    const current = rfq(['record-rate'], { status: 'Closed', comparison });
    const { fixture, root, port } = await render(RfqDetailPage, current);
    expect(action(root, 'sourcing.recordRate')!.disabled).toBe(true);
    type(root, '#rateValue', ' 5.4321 ');
    type(root, '#rateDate', '2026-12-04');
    type(root, '#rateReason', 'PTAX indisponível');
    await settle(fixture);
    submit(root, 'form[aria-labelledby=manual-rate-title]');
    await settle(fixture);
    expect(port.recordRate).toHaveBeenCalledWith(current, {
      currency: 'USD',
      rate: '5.4321',
      quoteDate: '2026-12-04',
      reason: 'PTAX indisponível',
    });
  });

  it('shows how the newest e-mail of each supplier ended, with what to do about a failure', async () => {
    const current = rfq(['remind']);
    const { fixture, root, port } = await render(RfqDetailPage, current);
    const [sent, failed] = current.invitations.map((item) => item.supplierId);
    port.deliveries.mockResolvedValue(
      success([
        { supplierId: sent, kind: 'Invitation', status: 'Sent', at: '2027-01-02T12:00:00Z' },
        {
          supplierId: failed,
          kind: 'Reminder',
          status: 'Failed',
          failureCode: 'email.missing-address',
          at: '2027-01-02T12:00:00Z',
        },
        {
          supplierId: current.invitations[2].supplierId,
          kind: 'Invitation',
          status: 'Recorded',
          at: '2027-01-02T12:00:00Z',
        },
      ]),
    );
    await fixture.componentInstance.load();
    await settle(fixture);
    const texts = () =>
      [...root.querySelectorAll('.supplier-email')].map((item) =>
        item.textContent?.replace(/\s+/g, ' ').trim(),
      );

    expect(texts()).toEqual([
      'sourcing.emails.Invitation.Sent',
      'sourcing.emails.Reminder.Failed purchasing.notificationFailures.missing-address. sourcing.emails.tryReminder',
    ]);

    port.deliveries.mockResolvedValue(success([]));
    await fixture.componentInstance.remind();
    await settle(fixture);
    expect(texts()).toEqual([]);
  });

  it('extends, reminds, closes and cancels with the reasons each action needs', async () => {
    const current = rfq(['extend-deadline', 'remind', 'close', 'close-early', 'cancel']);
    const { fixture, root, port } = await render(RfqDetailPage, current);
    click(root, 'sourcing.extend');
    await settle(fixture);
    type(root, '#newDeadline', '2027-01-20T12:00');
    type(root, '#extendReason', 'Fornecedores pediram prazo');
    await settle(fixture);
    submit(root, '#extend-form');
    await settle(fixture);
    expect(port.extendDeadline).toHaveBeenCalledWith(
      current,
      new Date('2027-01-20T12:00').toISOString(),
      'Fornecedores pediram prazo',
    );
    expect(root.querySelector('[role=dialog]')).toBeNull();
    await fixture.componentInstance.remind();
    expect(port.remind).toHaveBeenCalledWith(current);
    click(root, 'sourcing.close');
    await settle(fixture);
    expect(port.close).toHaveBeenLastCalledWith(current);

    for (const [label, call] of [
      ['sourcing.closeEarly', port.close],
      ['sourcing.cancel', port.cancel],
    ] as const) {
      click(root, label);
      await settle(fixture);
      const dialog = find(root, '[role=dialog]');
      type(dialog, '#action-reason', 'Necessidade cancelada');
      await settle(fixture);
      click(dialog, label);
      await settle(fixture);
      expect(call).toHaveBeenLastCalledWith(current, 'Necessidade cancelada');
    }
  });

  it('shows a load failure', async () => {
    const { fixture, root, port } = await render(RfqDetailPage, rfq([]));
    port.get.mockResolvedValueOnce(problem('forbidden', 'auth.forbidden') as never);
    await fixture.componentInstance.load();
    await settle(fixture);
    expect(text(root.querySelector('[data-testid=problem-feedback]'))).toContain('auth.forbidden');
  });
});
