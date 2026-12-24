import type { Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { success } from '@application/common/result';
import type {
  PurchaseOrder,
  PurchaseOrderAction,
  PurchasingPort,
  Receipt,
} from '@application/purchasing/purchasing';
import { PURCHASING_PORT } from '../state/ports';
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
import { PurchaseOrderDetailPage } from './purchase-order-detail.page';
import { PurchaseOrdersPage } from './purchase-orders.page';
import { ReceiptDetailPage } from './receipt-detail.page';
import { ReceiptEditorPage } from './receipt-editor.page';

const REASON = 'Fornecedor sem estoque';
const brl = (amount: string) => ({ amount, currency: 'BRL' });

function order(
  allowedActions: readonly PurchaseOrderAction[],
  extra: Partial<PurchaseOrder> = {},
): PurchaseOrder {
  const line = {
    kind: 'Good',
    unitCode: 'UN',
    unitDecimals: 0,
    quantity: '10',
    promisedDeliveryDate: '2027-01-10',
    receivedQuantity: '4',
    acceptedQuantity: '4',
    rejectedQuantity: '0',
    remainingQuantity: '6',
    receiptCap: '10',
    unitPrice: brl('900.00'),
    lineTotal: brl('9000.00'),
  };
  return {
    id: 'po1',
    number: 'PO-2026-000001',
    status: 'PartiallyReceived',
    version: '6',
    requisitionId: 'r1',
    requisitionNumber: 'REQ-1',
    rfqId: 'rfq1',
    rfqNumber: 'RFQ-1',
    supplier: { supplierId: 's1', legalName: 'Fornecedor A', country: 'BR', taxId: '11222333' },
    currency: 'BRL',
    freight: brl('0.00'),
    discount: brl('0.00'),
    taxesIncluded: brl('0.00'),
    total: brl('16200.00'),
    paymentTerms: '30 dias',
    lines: [
      { ...line, lineNumber: 1, description: 'Notebook 14', shortClosed: false },
      { ...line, lineNumber: 2, description: 'Linha encerrada', shortClosed: true },
    ],
    shortClosed: false,
    documentStatus: 'Ready',
    documentAttempts: 1,
    notificationStatus: 'Sent',
    notificationAttempts: 1,
    receivingPolicy: 'v1',
    pricesVisible: true,
    allowedActions,
    ...extra,
  };
}

const receipt: Receipt = {
  id: 'rc1',
  number: 'RCV-1',
  version: '2',
  purchaseOrderId: 'po1',
  purchaseOrderNumber: 'PO-2026-000001',
  receivedOn: '2026-12-20',
  policy: 'v1',
  hasDiscrepancy: true,
  postedAt: '2026-12-20T12:00:00Z',
  lines: [
    {
      poLineNumber: 1,
      description: 'Notebook 14',
      unitCode: 'UN',
      receivedQuantity: '5',
      acceptedQuantity: '4',
      rejectedQuantity: '1',
      correctedAcceptedQuantity: '4',
      discrepancyType: 'Damaged',
      discrepancyNotes: 'Tela quebrada',
    },
  ],
  corrections: [],
  attachments: [
    { id: 'a1', fileId: 'f1', fileName: 'nota.pdf', mediaType: 'application/pdf', length: 2048 },
  ],
  canCorrect: true,
};

function purchasingPort(current: PurchaseOrder) {
  const answer = () => vi.fn(async () => success(current));
  return {
    list: vi.fn(async () =>
      success(
        page([
          {
            id: 'po1',
            status: 'Draft',
            requisitionNumber: 'REQ-1',
            supplierName: 'Fornecedor A',
            total: brl('16200.00'),
            lineCount: 1,
            documentStatus: 'NotRequested',
            notificationStatus: 'NotRequested',
            earliestPromisedDate: '2027-01-10',
            updatedAt: '2026-12-20T12:00:00Z',
          },
        ]),
      ),
    ),
    get: answer(),
    history: vi.fn(async () =>
      success([{ sequence: 1, action: 'issued', to: 'Issued', at: '2026-12-20T12:00:00Z' }]),
    ),
    update: answer(),
    issue: answer(),
    cancel: answer(),
    shortClose: answer(),
    retryDocument: answer(),
    retryNotification: answer(),
    downloadDocument: vi.fn(async () => success(undefined)),
    receipts: vi.fn(async () => success(page([receipt]))),
    receipt: vi.fn(async () => success(receipt)),
    postReceipt: vi.fn(async () => success({ receipt, order: current })),
    correct: vi.fn(async () =>
      success({
        receipt: {
          ...receipt,
          corrections: [
            {
              sequence: 1,
              poLineNumber: 1,
              acceptedDelta: '-1',
              reason: REASON,
              at: '2026-12-21T12:00:00Z',
            },
          ],
        },
        order: current,
      }),
    ),
  };
}

async function render<T>(
  component: Type<T>,
  current = order([]),
  data: Record<string, unknown> = {},
) {
  const port = purchasingPort(current);
  TestBed.configureTestingModule({
    imports: [component],
    providers: [
      ...provideTestTransloco(),
      ...provideTestRoute({ id: 'po1' }, data),
      ...provideTestSession(['files.upload']),
      provideTestFiles(),
      { provide: PURCHASING_PORT, useValue: port as unknown as PurchasingPort },
    ],
  });
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const fixture = TestBed.createComponent(component);
  await settle(fixture);
  return { fixture, port, navigate, root: fixture.nativeElement as HTMLElement };
}

describe('PurchaseOrdersPage', () => {
  it('opens on the drafts created from approved awards and filters on the server', async () => {
    const { fixture, root, port } = await render(PurchaseOrdersPage);
    expect(port.list).toHaveBeenCalledWith({ page: 1, pageSize: 50, status: 'Draft', q: '' });
    expect(text(root.querySelector('[data-order=po1]'))).toContain('16.200,00');
    find(root, '[data-filter=Completed]').click();
    await settle(fixture);
    expect(port.list).toHaveBeenLastCalledWith(expect.objectContaining({ status: 'Completed' }));
    type(root, '#orderSearch', ' PO-2026 ');
    click(root, 'common.search');
    await settle(fixture);
    expect(port.list).toHaveBeenCalledWith({
      page: 1,
      pageSize: 50,
      status: 'Completed',
      q: 'PO-2026',
    });
  });

  it('is a price-free receiving queue under /receiving (PUR-011)', async () => {
    const { root, port } = await render(PurchaseOrdersPage, undefined, { receiving: true });
    expect(port.list).toHaveBeenCalledWith(
      expect.objectContaining({ status: 'Issued,PartiallyReceived' }),
    );
    expect(root.querySelector('app-filter-pills')).toBeNull();
    expect(text(root.querySelector('[data-order=po1]'))).not.toContain('16.200,00');
  });
});

describe('PurchaseOrderDetailPage (PUR-002..011)', () => {
  it('hides prices the server withholds', async () => {
    const visible = await render(PurchaseOrderDetailPage);
    expect(text(visible.root)).toContain('16.200,00');
    TestBed.resetTestingModule();
    const hidden = await render(PurchaseOrderDetailPage, order([], { pricesVisible: false }));
    expect(text(hidden.root)).not.toContain('16.200,00');
    expect(text(hidden.root)).not.toContain('purchasing.unitPrice');
    expect(hidden.root.querySelector('#order-actions')).toBeNull();
  });

  it('saves the draft-only delivery fields and promised dates', async () => {
    const current = order(['update'], { status: 'Draft', number: undefined });
    const { fixture, root, port } = await render(PurchaseOrderDetailPage, current);
    expect(port.receipts).not.toHaveBeenCalled();
    type(root, '#deliveryAddress', ' Rua Sintética 100 ');
    type(root, '#orderNotes', 'Doca 2');
    type(root, '#promised-1', '2027-01-15');
    submit(root);
    await settle(fixture);
    expect(port.update).toHaveBeenCalledWith(current, {
      deliveryAddress: 'Rua Sintética 100',
      notes: 'Doca 2',
      promisedDates: [{ lineNumber: 1, date: '2027-01-15' }],
    });
    expect(text(root.querySelector('[role=status]'))).toBe('purchasing.announce.saved');
  });

  it('issues after a confirmation without reason', async () => {
    const current = order(['issue'], { status: 'Draft' });
    const { fixture, root, port } = await render(PurchaseOrderDetailPage, current);
    click(root, 'purchasing.issue');
    await settle(fixture);
    expect(port.issue).not.toHaveBeenCalled();
    expect(root.querySelector('#orderReason')).toBeNull();
    submit(root);
    await settle(fixture);
    expect(port.issue).toHaveBeenCalledWith(current);
  });

  it('requires a reason to cancel or short close', async () => {
    const current = order(['cancel', 'short-close']);
    const { fixture, root, port } = await render(PurchaseOrderDetailPage, current);
    click(root, 'purchasing.cancel');
    await settle(fixture);
    submit(root);
    await settle(fixture);
    expect(root.querySelector('#orderReasonError')).not.toBeNull();
    expect(port.cancel).not.toHaveBeenCalled();
    type(root, '#orderReason', REASON);
    submit(root);
    await settle(fixture);
    expect(port.cancel).toHaveBeenCalledWith(current, REASON);

    click(root, 'purchasing.shortClose');
    await settle(fixture);
    type(root, '#orderReason', REASON);
    submit(root);
    await settle(fixture);
    expect(port.shortClose).toHaveBeenCalledWith(current, REASON);
  });

  it('shows failed deliveries, retries them and downloads the document (PUR-007)', async () => {
    const current = order(['retry-document', 'retry-notification', 'download-document'], {
      documentStatus: 'Failed',
      documentFailureCode: 'report.render-failed',
      notificationStatus: 'Failed',
      notificationFailureCode: 'email.missing-address',
    });
    const { fixture, root, port } = await render(PurchaseOrderDetailPage, current);
    expect(text(root.querySelector('[data-document=Failed]'))).toContain('report.render-failed');
    expect(text(root.querySelector('[data-notification=Failed]'))).toContain(
      'purchasing.notificationFailures.missing-address',
    );
    expect(text(root.querySelector('[data-receipt=RCV-1]'))).toContain('purchasing.discrepancy');
    click(root, 'purchasing.retryDocument');
    await settle(fixture);
    click(root, 'purchasing.retryNotification');
    await settle(fixture);
    expect(port.retryDocument).toHaveBeenCalledWith(current);
    expect(port.retryNotification).toHaveBeenCalledWith(current);
    port.downloadDocument.mockResolvedValueOnce(
      problem('conflict', 'purchase-order.document-not-ready') as never,
    );
    click(root, 'purchasing.downloadDocument');
    await settle(fixture);
    expect(text(root)).toContain('purchasing.problems.purchase-order-document-not-ready');
  });

  it('reloads a stale order instead of retrying', async () => {
    const { fixture, root, port } = await render(
      PurchaseOrderDetailPage,
      order(['issue'], { status: 'Draft' }),
    );
    port.issue.mockResolvedValueOnce(problem('version-mismatch', 'version.mismatch') as never);
    click(root, 'purchasing.issue');
    await settle(fixture);
    submit(root);
    await settle(fixture);
    expect(port.issue).toHaveBeenCalledTimes(1);
    expect(port.get).toHaveBeenCalledTimes(2);
    expect(text(root)).toContain('purchasing.stale');
  });
});

describe('ReceiptEditorPage (RCV-002..005)', () => {
  it('lists open lines only and accepts everything received until the receiver splits it', async () => {
    const { fixture, root } = await render(ReceiptEditorPage, order(['receive']));
    expect(root.querySelectorAll('tbody tr')).toHaveLength(1);
    type(root, '#received-1', '5');
    await settle(fixture);
    expect(find<HTMLInputElement>(root, '#accepted-1').value).toBe('5');
    type(root, '#accepted-1', '4');
    type(root, '#received-1', '6');
    await settle(fixture);
    expect(find<HTMLInputElement>(root, '#accepted-1').value).toBe('4');
  });

  it('blocks an empty, an over-remaining and an unexplained rejected quantity', async () => {
    const { fixture, root, port } = await render(ReceiptEditorPage, order(['receive']));
    submit(root);
    await settle(fixture);
    expect(text(root.querySelector('[role=alert]'))).toBe('purchasing.noLines');
    type(root, '#received-1', '7');
    submit(root);
    await settle(fixture);
    expect(text(root.querySelector('#issues-1'))).toContain('purchasing.lineIssues.over-remaining');
    expect(find(root, '#received-1').getAttribute('aria-invalid')).toBe('true');
    type(root, '#received-1', '5');
    type(root, '#accepted-1', '4');
    type(root, '#rejected-1', '1');
    submit(root);
    await settle(fixture);
    expect(text(root.querySelector('#issues-1'))).toContain('discrepancy-type');
    expect(port.postReceipt).not.toHaveBeenCalled();
  });

  it('posts the discrepancy and opens the receipt with the recomputed order status', async () => {
    const { fixture, root, port, navigate } = await render(ReceiptEditorPage, order(['receive']));
    type(root, '#receivedOn', '2026-12-20');
    type(root, '#deliveryReference', 'NF-1');
    type(root, '#received-1', '5');
    type(root, '#accepted-1', '4');
    type(root, '#rejected-1', '1');
    type(root, '#type-1', 'Damaged');
    type(root, '#notes-1', 'Tela quebrada');
    chooseFiles(root, 'nota.pdf', 'errada.pdf');
    await settle(fixture);
    find(root, '[aria-label$="errada.pdf"]').click();
    submit(root);
    await settle(fixture);
    expect(port.postReceipt).toHaveBeenCalledWith({
      purchaseOrderId: 'po1',
      receivedOn: '2026-12-20',
      location: '',
      deliveryReference: 'NF-1',
      lines: [
        {
          poLineNumber: 1,
          received: '5',
          accepted: '4',
          rejected: '1',
          discrepancyType: 'Damaged',
          discrepancyNotes: 'Tela quebrada',
        },
      ],
      fileIds: ['file-nota.pdf'],
    });
    expect(navigate).toHaveBeenCalledWith(['/receiving/receipts', 'rc1'], {
      state: { orderStatus: 'PartiallyReceived' },
    });
  });

  it('keeps the draft on a rejected cap and reloads when the order changed', async () => {
    const { fixture, root, port } = await render(ReceiptEditorPage, order(['receive']));
    type(root, '#received-1', '5');
    port.postReceipt.mockResolvedValueOnce(
      problem('business-rule', 'receipt.over-receipt') as never,
    );
    submit(root);
    await settle(fixture);
    expect(text(root)).toContain('purchasing.problems.receipt-over-receipt');
    expect(find<HTMLInputElement>(root, '#received-1').value).toBe('5');
    port.postReceipt.mockResolvedValueOnce(
      problem('conflict', 'receipt.order-not-receivable') as never,
    );
    submit(root);
    await settle(fixture);
    expect(port.get).toHaveBeenCalledTimes(2);
  });
});

describe('ReceiptDetailPage (RCV-006, RCV-007)', () => {
  it('appends a signed correction with a reason', async () => {
    const { fixture, root, port } = await render(ReceiptDetailPage);
    expect(text(root.querySelector('[data-line="1"]'))).toContain('Tela quebrada');
    expect(action(root, 'attachments.download')).toBeDefined();
    type(root, '#correctionDelta', '-1');
    submit(root);
    await settle(fixture);
    expect(root.querySelector('#correctionReasonError')).not.toBeNull();
    type(root, '#correctionReason', REASON);
    type(root, '#correctionDelta', '1,5');
    submit(root);
    await settle(fixture);
    expect(port.correct).not.toHaveBeenCalled();
    type(root, '#correctionDelta', '-1');
    submit(root);
    await settle(fixture);
    expect(port.correct).toHaveBeenCalledWith(receipt, 1, '-1', REASON);
    expect(text(root.querySelector('[data-correction="1"]'))).toContain(REASON);
    expect(root.querySelector('[data-status=PartiallyReceived]')).not.toBeNull();
    expect(find<HTMLInputElement>(root, '#correctionDelta').value).toBe('');
  });

  it('offers no correction without the server permission', async () => {
    const { fixture, root, port } = await render(ReceiptDetailPage);
    port.receipt.mockResolvedValueOnce(success({ ...receipt, canCorrect: false }));
    await fixture.componentInstance.load();
    await settle(fixture);
    expect(root.querySelector('#receipt-correct')).toBeNull();
  });
});

describe('Summaries', () => {
  it('keeps every label in the same cell as its value', async () => {
    for (const component of [PurchaseOrderDetailPage, ReceiptDetailPage]) {
      const { root } = await render(component as Type<unknown>);
      const labels = [...root.querySelectorAll('.summary-grid dt')];
      expect(labels.length).toBeGreaterThan(3);
      for (const label of labels) expect(label.nextElementSibling?.tagName).toBe('DD');
      expect(root.querySelector('.summary-grid > dt')).toBeNull();
      TestBed.resetTestingModule();
    }
  });
});
