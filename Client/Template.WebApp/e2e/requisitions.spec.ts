import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page, type Route } from '@playwright/test';

/**
 * Phase 27 requisition journeys against a deterministic same-origin HTTP fixture that follows the v2 contract
 * (ETag/If-Match, Idempotency-Key, Problem Details). The backend functional and PostgreSQL suites prove the real
 * rules; these journeys prove the browser experience.
 */
interface RequisitionState {
  version: number;
  status: string;
  lines: object[];
  attachments: { id: string; fileId: string | null; fileName: string; length: number }[];
  uploads: string[];
  total: string;
  available: string;
  conflictOnFirstLine: boolean;
  insufficientOnSubmit: boolean;
  cancelReason?: string;
  ifMatchSeen: string[];
  idempotencyKeys: string[];
}

const requester = {
  userId: 'user-req',
  userName: 'maria',
  displayName: 'Maria Requisitante',
  permissions: [
    'organization.read',
    'catalog.read',
    'files.upload',
    'requisitions.create',
    'requisitions.submit',
    'requisitions.cancel-own',
  ],
};

function requisition(state: RequisitionState) {
  const actions: Record<string, string[]> = {
    Draft: ['edit', 'discard', 'attach', 'submit', 'cancel'],
    Submitted: ['attach', 'withdraw', 'cancel'],
    Cancelled: ['copy'],
  };
  return {
    id: 'r1',
    number: 'REQ-2027-000001',
    requesterId: requester.userId,
    costCenter: { id: 'c1', code: 'CC-OPS', name: 'Operações', departmentId: 'd1' },
    purpose: 'Notebooks para a equipe de suporte',
    neededBy: '2027-04-30',
    currency: 'BRL',
    estimatedTotal: { amount: state.total, currency: 'BRL' },
    status: state.status,
    revision: 1,
    createdAt: '2027-03-01T13:00:00Z',
    lines: state.lines,
    attachments: state.attachments,
    submissions:
      state.status === 'Draft'
        ? []
        : [{ revision: 1, submittedAt: '2027-03-01T13:05:00Z', lines: state.lines }],
    allowedActions: actions[state.status] ?? [],
    version: String(state.version),
  };
}

async function installFixture(page: Page, overrides: Partial<RequisitionState> = {}) {
  const state: RequisitionState = {
    version: 1,
    status: 'Draft',
    lines: [],
    attachments: [],
    uploads: [],
    total: '0.00',
    available: '1000.00',
    conflictOnFirstLine: false,
    insufficientOnSubmit: false,
    ifMatchSeen: [],
    idempotencyKeys: [],
    ...overrides,
  };
  let loggedIn = false;
  await page.route('**/api/v2/**', async (route: Route) => {
    const request = route.request();
    const path = new URL(request.url()).pathname;
    const method = request.method();
    const json = (body: unknown, status = 200) =>
      route.fulfill({
        status,
        contentType: status >= 400 ? 'application/problem+json' : 'application/json',
        headers:
          status < 400 && path.startsWith('/api/v2/purchase-requisitions/r1')
            ? { ETag: `"${state.version}"` }
            : {},
        body: JSON.stringify(body),
      });
    const page1 = (items: unknown[]) => ({
      items,
      page: 1,
      pageSize: 100,
      totalItems: items.length,
      totalPages: 1,
    });
    const ifMatch = request.headers()['if-match'];
    if (ifMatch) state.ifMatchSeen.push(ifMatch);
    const key = request.headers()['idempotency-key'];
    if (key) state.idempotencyKeys.push(key);

    if (path === '/api/v2/auth/sessions/refresh')
      return loggedIn
        ? json({ accessToken: 'token' })
        : json({ code: 'auth.session-expired' }, 401);
    if (path === '/api/v2/auth/sessions' && method === 'POST') {
      loggedIn = true;
      return json({ accessToken: 'token' });
    }
    if (path === '/api/v2/account/me') return json(requester);
    if (path === '/api/v2/cost-centers')
      return json(
        page1([
          {
            id: 'c1',
            code: 'CC-OPS',
            name: 'Operações',
            departmentId: 'd1',
            isActive: true,
            version: '1',
          },
        ]),
      );
    if (path === '/api/v2/categories')
      return json(page1([{ id: 'g1', code: 'IT', name: 'TI', isActive: true, version: '1' }]));
    if (path === '/api/v2/units-of-measure')
      return json(
        page1([
          {
            id: 'u1',
            code: 'UN',
            name: 'Unidade',
            allowedDecimals: 0,
            isActive: true,
            version: '1',
          },
        ]),
      );
    if (path === '/api/v2/catalog-items') return json(page1([]));
    if (path === '/api/v2/purchase-requisitions' && method === 'GET')
      return json(page1([requisition(state)]));
    if (path === '/api/v2/purchase-requisitions' && method === 'POST')
      return json(requisition(state), 201);
    if (path === '/api/v2/purchase-requisitions/r1' && method === 'GET')
      return json(requisition(state));
    if (path === '/api/v2/purchase-requisitions/r1/lines' && method === 'POST') {
      if (state.conflictOnFirstLine) {
        state.conflictOnFirstLine = false;
        state.version += 1; // someone else saved the draft meanwhile
        return json(
          {
            code: 'concurrency.version-mismatch',
            version: String(state.version),
            traceId: 'trace-412',
          },
          412,
        );
      }
      if (ifMatch !== `"${state.version}"`)
        return json({ code: 'concurrency.version-mismatch' }, 412);
      state.lines = [
        {
          lineNumber: 1,
          description: 'Notebook 14',
          kind: 'Good',
          categoryId: 'g1',
          categoryCode: 'IT',
          unitOfMeasureId: 'u1',
          unitCode: 'UN',
          quantity: '2',
          estimatedUnitPrice: { amount: '150.00', currency: 'BRL' },
          lineTotal: { amount: '300.00', currency: 'BRL' },
        },
      ];
      state.total = '300.00';
      state.version += 1;
      return json(requisition(state));
    }
    if (path === '/api/v2/files' && method === 'POST') {
      const body = request.postDataBuffer()!.toString('latin1');
      const fileName = /filename="([^"]+)"/.exec(body)![1]!;
      expect(body).toContain('purchase-requisition');
      if (fileName === 'fora-do-ar.pdf')
        return json({ code: 'file.unavailable', traceId: 'trace-503' }, 503);
      if (fileName === 'infectado.pdf')
        return json({ code: 'file.infected', traceId: 'trace-422' }, 422);
      if (fileName === 'sem-antivirus.pdf')
        return json({ code: 'file.scan-unavailable', traceId: 'trace-503' }, 503);
      state.uploads.push(fileName);
      return json({ id: `file-${fileName}`, fileName, mediaType: 'x', length: 2048 }, 201);
    }
    if (path === '/api/v2/files/file-escopo.pdf/content')
      return route.fulfill({ contentType: 'application/pdf', body: '%PDF-1.4 escopo' });
    if (path === '/api/v2/purchase-requisitions/r1/attachments') {
      if (ifMatch !== `"${state.version}"`)
        return json({ code: 'concurrency.version-mismatch' }, 412);
      const { fileId } = request.postDataJSON() as { fileId: string };
      const id = `a${state.uploads.length}`;
      state.attachments.push({ id, fileId, fileName: fileId.slice(5), length: 2048 });
      state.version += 1;
      return json(requisition(state));
    }
    if (path.startsWith('/api/v2/purchase-requisitions/r1/attachments/') && method === 'DELETE') {
      state.attachments = state.attachments.filter((item) => !path.endsWith(`/${item.id}`));
      state.version += 1;
      return json(requisition(state));
    }
    if (path === '/api/v2/purchase-requisitions/r1/budget-availability')
      return json({
        costCenterId: 'c1',
        currency: 'BRL',
        asOfDate: '2027-03-01',
        hasOpenAllocation: true,
        fiscalPeriodCode: 'FY27',
        available: { amount: state.available, currency: 'BRL' },
        reserved: { amount: '0.00', currency: 'BRL' },
      });
    if (path === '/api/v2/purchase-requisitions/r1/submit') {
      if (state.insufficientOnSubmit)
        return json(
          {
            code: 'budget.insufficient',
            ruleId: 'BUD-005',
            detail: 'The available budget is lower than the requested amount.',
            traceId: 'trace-422',
          },
          422,
        );
      state.status = 'Submitted';
      state.version += 1;
      return json(requisition(state));
    }
    if (path === '/api/v2/purchase-requisitions/r1/cancel') {
      state.cancelReason = (request.postDataJSON() as { reason: string }).reason;
      state.status = 'Cancelled';
      state.version += 1;
      return json(requisition(state));
    }
    if (path === '/api/v2/purchase-requisitions/r1/history') {
      const entries = [
        { kind: 'state', at: '2027-03-01T13:00:00Z', to: 'Draft', correlationId: 't' },
        ...(state.status !== 'Draft'
          ? [
              {
                kind: 'reservation',
                at: '2027-03-01T13:05:00Z',
                to: 'Reserved',
                amount: { amount: '300.00', currency: 'BRL' },
                correlationId: 't',
              },
              {
                kind: 'state',
                at: '2027-03-01T13:05:00Z',
                from: 'Draft',
                to: 'Submitted',
                correlationId: 't',
              },
            ]
          : []),
        ...(state.status === 'Cancelled'
          ? [
              {
                kind: 'reservation',
                at: '2027-03-01T13:10:00Z',
                from: 'Reserved',
                to: 'Released',
                reasonCode: 'Cancelled',
                amount: { amount: '300.00', currency: 'BRL' },
                correlationId: 't',
              },
              {
                kind: 'state',
                at: '2027-03-01T13:10:00Z',
                from: 'Submitted',
                to: 'Cancelled',
                reason: state.cancelReason,
                correlationId: 't',
              },
            ]
          : []),
      ];
      return json({ requisitionId: 'r1', entries });
    }
    return json({ code: 'fixture.unhandled', detail: `${method} ${path}` }, 500);
  });
  return state;
}

async function axeViolations(page: Page) {
  const result = await new AxeBuilder({ page }).analyze();
  return result.violations.map(
    (violation) =>
      `${violation.id}: ${violation.nodes.map((node) => node.target.join(' ')).join(' | ')}`,
  );
}

async function login(page: Page) {
  await page.goto('/');
  await page.getByLabel('Usuário').fill('maria');
  await page.getByLabel('Senha').fill('secret');
  await page.getByRole('button', { name: 'Acessar' }).click();
  await expect(page.getByRole('heading', { name: 'Painel' })).toBeVisible();
}

async function createDraftWithLine(page: Page) {
  await page
    .getByRole('navigation', { name: 'Principal' })
    .getByRole('link', { name: 'Requisições' })
    .click();
  await page.getByRole('link', { name: 'Nova requisição' }).click();
  await page.getByLabel('Centro de custo').selectOption('c1');
  await page.getByLabel('Necessário até').fill('2027-04-30');
  await page.getByLabel('Finalidade').fill('Notebooks para a equipe de suporte');
  await page.getByRole('button', { name: 'Salvar' }).first().click();
  await expect(page).toHaveURL(/\/requisitions\/r1\/edit$/);
  await page.getByLabel('Descrição').fill('Notebook 14');
  await page.getByLabel('Categorias').selectOption('g1');
  await page.getByLabel('Unidades de medida').selectOption('u1');
  await page.getByLabel('Quantidade').fill('2');
  await page.getByLabel('Preço unitário estimado (BRL)').fill('150');
  await expect(page.getByTestId('line-preview')).toContainText('300.00');
}

test('requester creates a draft, resolves a 412 conflict, submits against budget and cancels with a reason', async ({
  page,
}) => {
  const state = await installFixture(page, { conflictOnFirstLine: true });
  await login(page);
  await page
    .getByRole('navigation', { name: 'Principal' })
    .getByRole('link', { name: 'Requisições' })
    .click();
  await expect(page.getByRole('heading', { name: 'Minhas requisições', level: 1 })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Requisições da equipe' })).toHaveCount(0);
  await createDraftWithLine(page);

  await page.getByRole('button', { name: 'Salvar' }).nth(1).click();
  await expect(
    page.getByText('Outra pessoa alterou este registro. Recarregue para ver a versão atual.'),
  ).toBeVisible();
  await page.getByText('Detalhes técnicos').click();
  await expect(page.getByText('trace-412')).toBeVisible();
  await page.getByRole('button', { name: 'Recarregar versão atual' }).click();
  await page.getByRole('button', { name: 'Salvar' }).nth(1).click();
  await expect(page.getByText('Total estimado')).toBeVisible();
  await expect(page.getByRole('cell', { name: 'Notebook 14 (IT)' })).toBeVisible();
  await expect(page.getByTestId('available')).toContainText('1.000,00');
  expect(await axeViolations(page)).toEqual([]);

  await page.getByRole('button', { name: 'Submeter' }).click();
  await expect(page.getByRole('dialog')).toContainText('Total 300.00 BRL em 1 item(ns)');
  await page.getByRole('dialog').getByRole('button', { name: 'Submeter' }).click();
  await expect(page).toHaveURL(/\/requisitions\/r1$/);
  await expect(page.getByText('Submetida').first()).toBeVisible();
  await expect(page.getByText('Reserva orçamentária').first()).toBeVisible();

  await page.getByRole('button', { name: 'Cancelar requisição' }).click();
  await page.getByLabel('Motivo').fill('Compra duplicada com outro centro de custo');
  await page.getByRole('dialog').getByRole('button', { name: 'Cancelar requisição' }).click();
  await expect(page.getByTestId('closing-reason')).toContainText(
    'Compra duplicada com outro centro de custo',
  );
  await expect(page.getByRole('button', { name: 'Copiar como novo rascunho' })).toBeVisible();

  expect(state.ifMatchSeen).toContain('"2"');
  expect(state.idempotencyKeys.length).toBeGreaterThanOrEqual(4);
  expect(new Set(state.idempotencyKeys).size).toBe(state.idempotencyKeys.length);
});

test('insufficient budget is explained, the draft stays editable, and the list collapses to cards on mobile', async ({
  page,
}) => {
  await installFixture(page, { available: '250.00', insufficientOnSubmit: true });
  await login(page);
  await createDraftWithLine(page);
  await page.getByRole('button', { name: 'Salvar' }).nth(1).click();
  await expect(page.getByText('A prévia indica saldo insuficiente')).toBeVisible();

  await page.getByRole('button', { name: 'Submeter' }).click();
  await page.getByRole('dialog').getByRole('button', { name: 'Submeter' }).click();
  await expect(page.getByText('Saldo orçamentário insuficiente.')).toBeVisible();
  await page.getByText('Detalhes técnicos').click();
  await expect(page.getByText('BUD-005')).toBeVisible();
  await expect(page).toHaveURL(/\/requisitions\/r1\/edit$/);
  await expect(page.getByRole('button', { name: 'Submeter' })).toBeEnabled();

  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto('/requisitions/mine');
  await expect(page.getByRole('heading', { name: 'Minhas requisições' })).toBeVisible();
  const header = page.locator('thead');
  await expect(header).toHaveCSS('position', 'absolute');
  await expect(page.getByText('REQ-2027-000001')).toBeVisible();
  expect(await axeViolations(page)).toEqual([]);

  const bar = page.getByRole('navigation', { name: 'Acesso rápido' });
  await expect(bar.getByRole('link', { name: 'Requisições' })).toHaveAttribute(
    'aria-current',
    'page',
  );
  await page.goto('/requisitions/r1/edit');
  const submit = page.getByRole('button', { name: 'Submeter' });
  await submit.scrollIntoViewIfNeeded();
  await page.evaluate(() => window.scrollTo(0, document.documentElement.scrollHeight));
  const [last, fixed] = [(await submit.boundingBox())!, (await bar.boundingBox())!];
  expect(last.y + last.height).toBeLessThanOrEqual(fixed.y);
  await bar.getByRole('link', { name: 'Painel' }).click();
  await expect(page.getByRole('heading', { name: 'Painel' })).toBeVisible();
  await page.getByRole('button', { name: 'Menu', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Sair em todos os dispositivos' })).toBeVisible();
});

for (const colorScheme of ['light', 'dark'] as const)
  test(`requester attaches, downloads and removes files in the ${colorScheme} theme`, async ({
    page,
  }) => {
    await page.emulateMedia({ colorScheme });
    const old = { id: 'a0', fileId: null, fileName: 'antigo.pdf', length: 900 };
    const state = await installFixture(page, { attachments: [old] });
    await login(page);
    await page.goto('/requisitions/r1/edit');
    const files = page.getByRole('list', { name: 'Arquivos anexados' });
    await expect(files.getByText('só os dados foram registrados')).toBeVisible();
    await expect(files.getByRole('button', { name: /^Baixar/ })).toHaveCount(0);

    const chooser = page.waitForEvent('filechooser');
    await page.getByRole('button', { name: 'Escolher arquivos' }).click();
    const pdf = (name: string) => ({
      name,
      mimeType: 'application/pdf',
      buffer: Buffer.from('%PDF-1.4'),
    });
    await (
      await chooser
    ).setFiles([
      pdf('escopo.pdf'),
      { name: 'instalar.exe', mimeType: 'application/octet-stream', buffer: Buffer.from('MZ') },
      { name: 'grande.pdf', mimeType: '', buffer: Buffer.alloc(10 * 1024 * 1024 + 1) },
      pdf('foto.png'),
    ]);
    await expect(files.getByText('foto.png')).toBeVisible();
    expect(state.uploads).toEqual(['escopo.pdf', 'foto.png']);
    const refused = page.getByRole('alert');
    await expect(refused).toContainText('instalar.exe: este tipo de arquivo não é aceito.');
    await expect(refused).toContainText('grande.pdf: o arquivo tem mais de 10 MB.');
    expect(await axeViolations(page)).toEqual([]);

    const download = page.waitForEvent('download');
    await page.getByRole('button', { name: 'Baixar: escopo.pdf' }).click();
    expect((await download).suggestedFilename()).toBe('escopo.pdf');
    await page.getByRole('button', { name: 'Remover: foto.png' }).click();
    await expect(files.getByText('foto.png')).toHaveCount(0);

    await page.locator('input[type=file]').setInputFiles([pdf('fora-do-ar.pdf'), pdf('b.pdf')]);
    await expect(page.getByText('O arquivo está temporariamente indisponível.')).toBeVisible();
    await expect(refused.getByText('b.pdf')).toBeVisible();
    await page.locator('input[type=file]').setInputFiles([pdf('sem-antivirus.pdf')]);
    await expect(page.getByText('O antivírus não respondeu')).toBeVisible();
    await page.locator('input[type=file]').setInputFiles([pdf('infectado.pdf')]);
    await expect(page.getByText('O antivírus encontrou uma ameaça neste arquivo.')).toBeVisible();
    await expect(files.getByText('infectado.pdf')).toHaveCount(0);
    await page.setViewportSize({ width: 360, height: 780 });
    expect(await axeViolations(page)).toEqual([]);
    const width = await page.evaluate(() => document.documentElement.scrollWidth);
    expect(width).toBeLessThanOrEqual(360);
  });
