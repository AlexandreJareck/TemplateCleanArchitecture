import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page, type Route } from '@playwright/test';

/**
 * User administration (USR-001..008), access links (SEC-011, SEC-012), two-step sign-in (SEC-013..015) and the forced change of a temporary password, against a same-origin fixture of
 * the v2 contract. Backend suites prove the rules; these journeys prove the browser experience and accessibility.
 */
interface User {
  userId: string;
  userName: string;
  displayName: string;
  email: string | null;
  isActive: boolean;
  mustChangePassword: boolean;
  twoStepEnabled: boolean;
  roles: string[];
  version: string;
}

const ROLES = [
  'Administrator',
  'Auditor',
  'BudgetController',
  'Buyer',
  'CostCenterManager',
  'DepartmentHead',
  'FinanceApprover',
  'ProcurementManager',
  'Receiver',
  'Requester',
];

const person = (userId: string, userName: string, displayName: string, roles: string[]): User => ({
  userId,
  userName,
  displayName,
  email: `${userName}@empresa.test`,
  isActive: true,
  mustChangePassword: false,
  twoStepEnabled: false,
  roles,
  version: '1',
});

async function installFixture(page: Page, options: { temporary?: boolean } = {}) {
  const state = {
    temporary: options.temporary ?? false,
    password: 'Provisoria#1',
    users: [
      person('u-admin', 'admin.demo', 'Alice Administradora', ['Administrator']),
      person('u-bruno', 'bruno.lima', 'Bruno Lima', ['Buyer', 'Requester']),
      {
        ...person('u-carla', 'carla.dias', 'Carla Dias', ['ProcurementManager', 'FinanceApprover']),
        isActive: false,
      },
    ] as User[],
    headers: [] as Record<string, string>[],
    token: 'link-token-1' as string | undefined,
    requests: [] as string[],
    twoStep: false,
  };
  let loggedIn = false;
  await page.route('**/api/v2/**', async (route: Route) => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname;
    const method = request.method();
    const json = (body: unknown, status = 200) =>
      route.fulfill({
        status,
        contentType: status >= 400 ? 'application/problem+json' : 'application/json',
        body: JSON.stringify(body),
      });
    if (path === '/api/v2/auth/sessions/refresh')
      return loggedIn
        ? json({ accessToken: 'token' })
        : json({ code: 'auth.session-expired' }, 401);
    if (path === '/api/v2/auth/sessions' && method === 'POST') {
      const { code } = request.postDataJSON();
      if (state.twoStep && !code) return json({ code: 'auth.two-step-required' }, 401);
      if (state.twoStep && code !== '654321')
        return json({ code: 'auth.two-step-code-invalid' }, 401);
      loggedIn = !options.temporary || request.postDataJSON().password === state.password;
      return loggedIn
        ? json({ accessToken: 'token' })
        : json({ code: 'auth.invalid-credentials' }, 401);
    }
    if (path === '/api/v2/auth/access-links') {
      state.requests.push(request.postDataJSON().identifier);
      return route.fulfill({ status: 202 });
    }
    if (path.startsWith('/api/v2/auth/access-links/')) {
      const body = request.postDataJSON();
      if (body.token !== state.token) return json({ code: 'auth.access-link-invalid' }, 410);
      if (path.endsWith('/check'))
        return json({ userName: 'admin.demo', purpose: 'FirstAccess', expiresAt: '2030-01-01' });
      state.token = undefined;
      return route.fulfill({ status: 204 });
    }
    if (path === '/api/v2/account/me')
      return json({
        userId: 'u-admin',
        userName: 'admin.demo',
        displayName: 'Alice Administradora',
        roles: ['Administrator'],
        permissions: state.temporary ? [] : ['access.users.manage', 'audit.read'],
        mustChangePassword: state.temporary,
      });
    if (path === '/api/v2/account/two-step')
      return json({
        isAvailable: true,
        isEnabled: state.twoStep,
        enabledAt: state.twoStep ? '2026-12-24T12:00:00Z' : null,
        recoveryCodesLeft: state.twoStep ? 10 : 0,
      });
    if (path.startsWith('/api/v2/account/two-step/')) {
      const body = request.postDataJSON();
      if (path.endsWith('/setup'))
        return json({
          manualKey: 'JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP',
          uri: 'otpauth://totp/x',
          qrPath: 'M4 4h7v1h-7zM18 4h7v1h-7zM4 18h7v7h-7zM12 12h5v5h-5z',
          qrSize: 29,
        });
      if (body.code !== '654321') return json({ code: 'auth.two-step-code-invalid' }, 422);
      state.twoStep = !path.endsWith('/disable');
      return state.twoStep
        ? json({
            recoveryCodes: Array.from({ length: 10 }, (_, index) => `abcd${index}-efghj`),
          })
        : route.fulfill({ status: 204 });
    }
    if (path === '/api/v2/account/change-password') {
      const { password } = request.postDataJSON();
      if (password === state.password)
        return json({ code: 'validation', errors: { Password: ['must differ'] } }, 400);
      state.password = password;
      state.temporary = false;
      return json({ success: true });
    }
    if (path === '/api/v2/roles') return json(ROLES.map((name) => ({ name, permissions: [] })));
    if (path === '/api/v2/users' && method === 'GET') {
      const query = url.searchParams;
      const items = state.users.filter(
        (user) =>
          (!query.has('isActive') || String(user.isActive) === query.get('isActive')) &&
          (!query.has('role') || user.roles.includes(query.get('role')!)) &&
          (user.displayName + user.userName)
            .toLowerCase()
            .includes((query.get('q') ?? '').toLowerCase()),
      );
      return json({ items, page: 1, pageSize: 20, totalItems: items.length, totalPages: 1 });
    }
    if (path === '/api/v2/users' && method === 'POST') {
      const body = request.postDataJSON();
      if (state.users.some((user) => user.userName === body.userName))
        return json({ code: 'user.name-duplicate' }, 409);
      const created: User = {
        ...person(`u-${state.users.length}`, body.userName, body.displayName, body.roles),
        email: body.email,
        mustChangePassword: true,
      };
      state.users.push(created);
      return json(created, 201);
    }
    const [, id, action] = /^\/api\/v2\/users\/([^/]+)(?:\/(.+))?$/.exec(path) ?? [];
    const user = state.users.find((candidate) => candidate.userId === id);
    if (user && method === 'GET') return json(user);
    if (user && action === 'access-link') return json(user);
    if (user) {
      const headers = request.headers();
      state.headers.push(headers);
      if (headers['if-match'] !== `"${user.version}"`)
        return json({ code: 'concurrency.version-mismatch' }, 412);
      const body = request.postDataJSON();
      if (action === undefined) Object.assign(user, body);
      if (action === 'roles') user.roles = body.roles;
      if (action === 'deactivate') {
        if ((body.reason ?? '').length < 10) return json({ code: 'reason-required' }, 400);
        user.isActive = false;
      }
      if (action === 'remove-two-step') user.twoStepEnabled = false;
      if (action === 'reactivate') user.isActive = true;
      if (action === 'reset-password') user.mustChangePassword = true;
      user.version = String(Number(user.version) + 1);
      return json(user);
    }
    return json({ code: 'fixture.unhandled', detail: `${method} ${path}` }, 500);
  });
  return state;
}

async function signIn(page: Page, password = 'secret') {
  await page.goto('/login');
  await page.getByLabel('Usuário').fill('admin.demo');
  await page.getByLabel('Senha').fill(password);
  await page.getByRole('button', { name: 'Acessar' }).click();
}

const useTheme = (page: Page, theme: string) =>
  page.addInitScript((value) => localStorage.setItem('procurement-hub.theme', value), theme);

async function expectAccessible(page: Page) {
  // Drawers, dialogs and buttons animate; a scan in the middle measures a transient blend.
  await expect
    .poll(() => page.evaluate(() => document.getAnimations().length), { timeout: 5_000 })
    .toBe(0);
  expect((await new AxeBuilder({ page }).analyze()).violations).toEqual([]);
}

/** No horizontal scrolling of the page, whatever the content. */
const overflow = (page: Page) =>
  page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);

for (const theme of ['light', 'dark']) {
  test(`an administrator creates, changes and blocks a person (${theme})`, async ({ page }) => {
    await useTheme(page, theme);
    const state = await installFixture(page);
    await signIn(page);
    await page
      .getByRole('navigation', { name: 'Principal' })
      .getByRole('link', { name: 'Usuários' })
      .click();
    await expect(page.getByRole('heading', { name: 'Usuários', level: 1 })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Bloqueados 1' })).toBeVisible();
    await expect(page.getByText('Gerente de compras, Aprovador financeiro')).toBeVisible();
    await expectAccessible(page);

    await page.getByRole('button', { name: 'Novo usuário' }).click();
    const drawer = page.locator('app-form-drawer').getByRole('dialog');
    await drawer.getByLabel('Usuário', { exact: true }).fill('diego.reis');
    await drawer.getByLabel('Nome', { exact: true }).fill('Diego Reis');
    await drawer.getByLabel(/^Recebedor/).check();
    await expect(drawer.getByRole('button', { name: 'Criar usuário' })).toBeDisabled();
    await drawer.getByLabel(/^Gerar senha provisória/).check();
    await expectAccessible(page);
    await drawer.getByRole('button', { name: 'Criar usuário' }).click();
    await expect(drawer.getByRole('heading', { name: 'Senha provisória' })).toBeVisible();
    // The button is at the bottom of the drawer; the password shown once must be on screen without scrolling.
    await expect(drawer.locator('.password-card')).toBeInViewport({ ratio: 1 });
    await expect(drawer.locator('.password-card code')).toHaveText(/^\S{16}$/);
    await expectAccessible(page);

    await drawer.getByLabel(/^Comprador/).check();
    await drawer.getByRole('button', { name: 'Salvar papéis' }).click();
    await expect(drawer.getByText('Papéis salvos.')).toBeInViewport({ ratio: 1 });
    expect(state.users[3]!.roles.sort()).toEqual(['Buyer', 'Receiver']);

    await drawer.getByRole('button', { name: 'Bloquear acesso' }).click();
    const dialog = page.getByRole('dialog', { name: 'Bloquear Diego Reis?' });
    await dialog.getByLabel('Motivo').fill('curto');
    await dialog.getByRole('button', { name: 'Bloquear' }).click();
    await expect(drawer.getByText('Informe um motivo de 10 a 500 caracteres.')).toBeVisible();
    await drawer.getByRole('button', { name: 'Bloquear acesso' }).click();
    await dialog.getByLabel('Motivo').fill('Encerrou o contrato');
    await expectAccessible(page);
    await dialog.getByRole('button', { name: 'Bloquear' }).click();
    await expect(drawer.getByText('Acesso bloqueado.')).toBeVisible();
    expect(state.headers.at(-1)!['idempotency-key']).toBeTruthy();

    await drawer.getByRole('button', { name: 'Fechar' }).click();
    await expect(page.getByRole('button', { name: 'Bloqueados 2' })).toBeVisible();
  });

  test(`a person is invited by link and chooses a password (${theme})`, async ({ page }) => {
    await useTheme(page, theme);
    const state = await installFixture(page);
    await page.goto('/login');
    await page.getByRole('link', { name: 'Esqueci minha senha' }).click();
    await page.getByLabel('Usuário ou e-mail').fill('ninguem');
    await expectAccessible(page);
    await page.getByRole('button', { name: 'Enviar link' }).click();
    await expect(page.getByRole('heading', { name: 'Confira seu e-mail' })).toBeVisible();
    expect(state.requests).toEqual(['ninguem']);
    await expectAccessible(page);

    await page.goto('/access#link-token-1');
    await expect(page.getByRole('heading', { name: 'Crie sua senha' })).toBeVisible();
    await expect(page).toHaveURL(/\/access$/);
    await expect(page.getByLabel('Usuário')).toHaveValue('admin.demo');
    await expectAccessible(page);
    await page.getByLabel('Nova senha', { exact: true }).fill('SoMinha#2027');
    await page.getByLabel('Repita a nova senha').fill('SoMinha#2027');
    await page.getByRole('button', { name: 'Salvar e continuar' }).click();
    await expect(page.getByRole('heading', { name: 'Painel' })).toBeVisible();

    await page.goto('/access#link-token-1');
    await expect(page.getByRole('heading', { name: 'Este link não funciona mais' })).toBeVisible();
    await expectAccessible(page);

    await page.goto('/admin/users');
    await page.getByRole('button', { name: 'Bruno Lima' }).click();
    const drawer = page.locator('app-form-drawer').getByRole('dialog');
    await drawer.getByRole('button', { name: 'Enviar link de acesso' }).click();
    const dialog = page.getByRole('dialog', { name: 'Enviar link para Bruno Lima?' });
    await expectAccessible(page);
    await dialog.getByRole('button', { name: 'Enviar link' }).click();
    await expect(drawer.getByText('Link enviado por e-mail.')).toBeInViewport({ ratio: 1 });
  });

  test(`a person protects the account with an authenticator app (${theme})`, async ({ page }) => {
    await useTheme(page, theme);
    const state = await installFixture(page);
    state.users[1]!.twoStepEnabled = true;
    await signIn(page);
    await page.getByRole('link', { name: /Alice Administradora.*Segurança da conta/ }).click();
    await expect(page.getByRole('heading', { name: 'Segurança da conta' })).toBeVisible();
    await page.getByRole('button', { name: 'Ativar' }).click();
    await expect(page.getByLabel('Senha')).toBeFocused();
    await page.getByLabel('Senha').fill('secret');
    await page.getByRole('button', { name: 'Continuar' }).click();
    await expect(page.getByRole('img', { name: 'QR code para o aplicativo' })).toBeVisible();
    await expect(page.getByText('JBSW Y3DP EHPK 3PXP')).toBeVisible();
    await expectAccessible(page);
    await page.getByLabel('Código do aplicativo').fill('111111');
    await page.getByRole('button', { name: 'Ativar' }).click();
    await expect(page.getByRole('alert')).toContainText('Código errado, vencido ou já usado.');
    await page.getByLabel('Código do aplicativo').fill('654321');
    await page.getByRole('button', { name: 'Ativar' }).click();
    await expect(page.getByRole('heading', { name: 'Guarde seus códigos' })).toBeFocused();
    await expect(page.locator('.codes li')).toHaveCount(10);
    await expectAccessible(page);
    await page.getByRole('button', { name: 'Já guardei' }).click();
    await expect(page.getByText('Códigos de recuperação restantes: 10.')).toBeVisible();
    await expectAccessible(page);

    await signIn(page);
    await expect(page.getByRole('heading', { name: 'Confirme que é você' })).toBeVisible();
    await expect(page.getByLabel('Código')).toBeFocused();
    await expectAccessible(page);
    await page.getByLabel('Código').fill('000000');
    await page.getByRole('button', { name: 'Acessar' }).click();
    await expect(page.getByRole('alert')).toContainText('Código errado, vencido ou já usado.');
    await page.getByLabel('Código').fill('654321');
    await page.keyboard.press('Enter');
    await expect(page.getByRole('heading', { name: 'Painel' })).toBeVisible();

    await page.goto('/admin/users');
    await page.getByRole('button', { name: 'Bruno Lima' }).click();
    const drawer = page.locator('app-form-drawer').getByRole('dialog');
    await expect(drawer.getByText('Usa verificação em duas etapas')).toBeVisible();
    await drawer.getByRole('button', { name: 'Remover verificação em duas etapas' }).click();
    const dialog = page.getByRole('dialog', { name: 'Remover a verificação de Bruno Lima?' });
    await dialog.getByLabel('Motivo').fill('Perdeu o celular ontem');
    await expectAccessible(page);
    await dialog.getByRole('button', { name: 'Remover' }).click();
    await expect(drawer.getByText('Verificação em duas etapas removida.')).toBeInViewport({
      ratio: 1,
    });
    await expect(drawer.getByText('Usa verificação em duas etapas')).toHaveCount(0);
  });

  test(`a temporary password is changed before anything else (${theme})`, async ({ page }) => {
    await useTheme(page, theme);
    const state = await installFixture(page, { temporary: true });
    await signIn(page, state.password);
    await expect(page.getByRole('heading', { name: 'Crie sua nova senha' })).toBeVisible();
    await page.goto('/admin/users');
    await expect(page).toHaveURL(/\/new-password$/);
    await expectAccessible(page);

    const save = page.getByRole('button', { name: 'Salvar e continuar' });
    await page.getByLabel('Nova senha', { exact: true }).fill('Provisoria#1');
    await page.getByLabel('Repita a nova senha').fill('Provisoria#1');
    await save.click();
    await expect(page.getByRole('alert')).toHaveText('Escolha uma senha diferente da provisória.');
    await expectAccessible(page);

    await page.getByLabel('Nova senha', { exact: true }).fill('SoMinha#2027');
    await expect(save).toBeDisabled();
    await page.getByLabel('Repita a nova senha').fill('SoMinha#2027');
    await save.click();
    await expect(page.getByRole('heading', { name: 'Painel' })).toBeVisible();
    await page.goto('/new-password');
    await expect(page).toHaveURL(/\/$/);
  });
}

test('the own user offers no access change, and the screens fit a phone', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await installFixture(page);
  await signIn(page);
  await page
    .getByRole('navigation', { name: 'Acesso rápido' })
    .getByRole('link', { name: 'Usuários' })
    .click();
  await page.getByRole('button', { name: 'Alice Administradora' }).click();
  const drawer = page.locator('app-form-drawer').getByRole('dialog');
  await expect(drawer.getByText('Este é o seu usuário.')).toBeVisible();
  await expect(drawer.getByLabel(/^Administrador/)).toBeDisabled();
  await expect(drawer.getByRole('button', { name: 'Bloquear acesso' })).toHaveCount(0);
  expect(await overflow(page)).toBeLessThanOrEqual(0);
  await expectAccessible(page);

  await drawer.getByRole('button', { name: 'Fechar' }).click();
  await page.getByRole('button', { name: 'Menu', exact: true }).click();
  await page.getByRole('link', { name: 'Segurança da conta', exact: true }).click();
  await page.getByRole('button', { name: 'Ativar' }).click();
  await page.getByLabel('Senha').fill('secret');
  await page.getByRole('button', { name: 'Continuar' }).click();
  await expect(page.getByLabel('Código do aplicativo')).toBeVisible();
  expect(await overflow(page)).toBeLessThanOrEqual(0);
  await expectAccessible(page);
});
