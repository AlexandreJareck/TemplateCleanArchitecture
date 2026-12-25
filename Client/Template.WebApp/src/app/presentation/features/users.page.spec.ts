import { Clipboard } from '@angular/cdk/clipboard';
import { TestBed } from '@angular/core/testing';
import {
  unmetPasswordRules,
  type UserAdministrationPort,
  type UserDetail,
  type UserQuery,
} from '@application/access/user-administration';
import { success } from '@application/common/result';
import { USER_ADMINISTRATION_PORT } from '../state/ports';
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
import { UsersPage } from './users.page';

const ana: UserDetail = {
  id: 'u1',
  userName: 'ana.souza',
  displayName: 'Ana Souza',
  email: 'ana@empresa.test',
  active: true,
  roles: ['Buyer', 'Custom'],
  mustChangePassword: false,
  twoStepEnabled: false,
  version: '7',
};
const SELF = 'd0000000-0000-0000-0000-000000000001';

beforeEach(() => {
  Element.prototype.scrollIntoView ??= () => undefined; // not implemented by the test DOM
});

async function render(overrides: Partial<UserAdministrationPort> = {}, detail = ana) {
  const port = {
    list: vi.fn(async (query: UserQuery) => success(page(query.active === false ? [] : [detail]))),
    get: vi.fn(async () => success(detail)),
    roles: vi.fn(async () => success(['Auditor', 'Buyer'])),
    create: vi.fn(async () => success({ ...detail, mustChangePassword: true })),
    updateProfile: vi.fn(async () => success(detail)),
    changeRoles: vi.fn(async () => success({ ...detail, roles: ['Auditor'] })),
    changeActive: vi.fn(async (_user: UserDetail, active: boolean) =>
      success({ ...detail, active }),
    ),
    sendAccessLink: vi.fn(async () => success(detail)),
    removeTwoStep: vi.fn(async () => success({ ...detail, twoStepEnabled: false })),
    resetPassword: vi.fn(async () => success({ ...detail, mustChangePassword: true })),
    ...overrides,
  };
  TestBed.configureTestingModule({
    imports: [UsersPage],
    providers: [
      ...provideTestTransloco('pt-BR'),
      ...provideTestRoute(),
      ...provideTestSession(['access.users.manage']),
      { provide: USER_ADMINISTRATION_PORT, useValue: port },
    ],
  });
  const fixture = TestBed.createComponent(UsersPage);
  await settle(fixture);
  const root = fixture.nativeElement as HTMLElement;
  const press = async (label: string) => {
    click(root, label);
    await settle(fixture);
  };
  const toggle = async (role: string) => {
    find<HTMLInputElement>(root, `.role input[value="${role}"]`).click();
    await settle(fixture);
  };
  return { fixture, root, port, press, toggle };
}

describe('UsersPage', () => {
  it('lists people with translated roles and status, and filters on the server', async () => {
    const { fixture, root, port, press } = await render();
    const row = text(root.querySelector('tbody tr'));
    expect(row).toContain('Comprador, Custom');
    expect(row).toContain('Ativo');
    expect(text(find(root, '[data-filter=Blocked]'))).toBe('Bloqueados 0');

    find(root, '[data-filter=Blocked]').click();
    await settle(fixture);
    expect(port.list).toHaveBeenLastCalledWith(expect.objectContaining({ active: false }));
    expect(text(root)).toContain('Ninguém corresponde à busca e aos filtros.');

    type(root, '#userSearch', ' ana ');
    type(root, '#roleFilter', 'Auditor');
    await press('Pesquisar');
    submit(root, 'form.search');
    await settle(fixture);
    expect(port.list).toHaveBeenCalledWith(
      expect.objectContaining({ q: 'ana', role: 'Auditor', active: false, page: 1, pageSize: 20 }),
    );
  });

  it('creates a person and shows the generated password only until the drawer closes', async () => {
    const { fixture, root, port, press, toggle } = await render();
    await press('Novo usuário');
    const create = action(root, 'Criar usuário')!;
    expect(create.disabled).toBe(true);
    type(root, '#newUserName', ' ana.souza ');
    type(root, '#displayName', 'Ana Souza');
    type(root, '#userEmail', 'not-an-email');
    await settle(fixture);
    expect(create.disabled).toBe(true);
    type(root, '#userEmail', '');
    await settle(fixture);
    expect(create.disabled).toBe(true); // the link needs an address
    find(root, 'input[value=password]').click();
    await toggle('Buyer');
    await toggle('Auditor');
    await toggle('Auditor');
    expect(create.disabled).toBe(false);
    submit(root, '.sections form');
    await settle(fixture);

    const sent = vi.mocked(port.create).mock.calls[0]![0];
    expect(sent).toMatchObject({ userName: 'ana.souza', email: '', roles: ['Buyer'] });
    expect(unmetPasswordRules(sent.temporaryPassword!)).toEqual([]);
    expect(text(root.querySelector('.password-card code'))).toBe(sent.temporaryPassword);
    expect(text(root)).toContain('Ainda não criou a própria senha');

    const copy = vi.spyOn(TestBed.inject(Clipboard), 'copy').mockReturnValue(true);
    await press('Copiar senha');
    expect(copy).toHaveBeenCalledWith(sent.temporaryPassword);
    expect(action(root, 'Senha copiada')).toBeDefined();

    await toggle('Auditor');
    await press('Salvar papéis');
    expect(text(root.querySelector('.password-card code'))).toBe(sent.temporaryPassword);

    find(root, '.panel .close').click();
    await settle(fixture);
    await press('Ana Souza');
    expect(root.querySelector('.password-card')).toBeNull();
    expect(root.innerHTML).not.toContain(sent.temporaryPassword);
  });

  it('invites by link without generating a password, and sends another on request', async () => {
    const { fixture, root, port, press } = await render();
    await press('Novo usuário');
    type(root, '#newUserName', 'ana.souza');
    type(root, '#displayName', 'Ana Souza');
    type(root, '#userEmail', 'ana@empresa.test');
    await settle(fixture);
    submit(root, '.sections form');
    await settle(fixture);
    expect(vi.mocked(port.create).mock.calls[0]![0].temporaryPassword).toBeUndefined();
    expect(root.querySelector('.password-card')).toBeNull();
    expect(text(root)).toContain('Link enviado por e-mail.');

    await press('Enviar link de acesso');
    expect(text(root)).toContain('Enviar link para Ana Souza?');
    await press('Enviar link');
    expect(port.sendAccessLink).toHaveBeenCalledOnce();
  });

  it('asks for an address before a link can be sent', async () => {
    const { root, press } = await render({}, { ...ana, email: '' });
    await press('Ana Souza');
    expect(action(root, 'Enviar link de acesso')).toBeUndefined();
    expect(text(root)).toContain('Cadastre um e-mail');
  });

  it('keeps the typed data and names a duplicate user', async () => {
    const { fixture, root, press } = await render({
      create: async () => problem('conflict', 'user.name-duplicate'),
    });
    await press('Novo usuário');
    type(root, '#newUserName', 'ana.souza');
    type(root, '#displayName', 'Outra Ana');
    type(root, '#userEmail', 'ana@empresa.test');
    await settle(fixture);
    submit(root, '.sections form');
    await settle(fixture);
    expect(text(root)).toContain('Já existe alguém com este nome de usuário.');
    expect(find<HTMLInputElement>(root, '#displayName').value).toBe('Outra Ana');
    expect(root.querySelector('.password-card')).toBeNull();
  });

  it('saves the profile without losing a pending role choice, and the other way round', async () => {
    const { fixture, root, port, press, toggle } = await render();
    await press('Ana Souza');
    expect(action(root, 'Salvar papéis')!.disabled).toBe(true);
    await toggle('Auditor');
    type(root, '#displayName', ' Ana S. ');
    await settle(fixture);
    submit(root, '.sections form');
    await settle(fixture);
    expect(port.updateProfile).toHaveBeenCalledWith(ana, {
      displayName: 'Ana S.',
      email: 'ana@empresa.test',
    });
    expect(text(root)).toContain('Dados salvos.');

    type(root, '#displayName', 'Ana em edição');
    await settle(fixture);
    await press('Salvar papéis');
    expect(port.changeRoles).toHaveBeenCalledWith(ana, ['Buyer', 'Custom', 'Auditor']);
    expect(text(root)).toContain('Papéis salvos.');
    expect(find<HTMLInputElement>(root, '#displayName').value).toBe('Ana em edição');
  });

  it('blocks with a reason, unblocks without one and resets the password', async () => {
    const { fixture, root, port, press } = await render();
    await press('Ana Souza');
    await press('Bloquear acesso');
    expect(text(root)).toContain('Bloquear Ana Souza?');
    expect(action(root, 'Bloquear')!.disabled).toBe(true);
    type(root, '#action-reason', 'Saiu da empresa');
    await settle(fixture);
    await press('Bloquear');
    expect(port.changeActive).toHaveBeenLastCalledWith(ana, false, 'Saiu da empresa');
    expect(text(root)).toContain('As sessões abertas foram encerradas.');

    await press('Desbloquear acesso');
    await press('Desbloquear');
    expect(port.changeActive).toHaveBeenLastCalledWith(expect.anything(), true, '');
    expect(text(root)).toContain('Acesso liberado.');

    await press('Gerar nova senha');
    await press('Cancelar');
    expect(port.resetPassword).not.toHaveBeenCalled();
    await press('Gerar nova senha');
    await press('Gerar senha');
    const password = vi.mocked(port.resetPassword).mock.calls[0]![1];
    expect(text(root.querySelector('.password-card code'))).toBe(password);
  });

  it('offers no access change on the own user (USR-004)', async () => {
    const { root, press } = await render({}, { ...ana, id: SELF.toUpperCase() });
    await press('Ana Souza');
    expect(find<HTMLFieldSetElement>(root, 'fieldset.role-list').disabled).toBe(true);
    for (const label of [
      'Salvar papéis',
      'Enviar link de acesso',
      'Gerar nova senha',
      'Bloquear acesso',
    ])
      expect(action(root, label)).toBeUndefined();
    expect(text(root)).toContain('Este é o seu usuário.');
    expect(action(root, 'Salvar dados')).toBeDefined();
  });

  it('shows a refusal inside the drawer and reloads a changed user on request', async () => {
    const { root, port, press, toggle } = await render({
      changeRoles: async () => problem('version-mismatch', 'concurrency.version-mismatch'),
    });
    await press('Ana Souza');
    await toggle('Auditor');
    await press('Salvar papéis');
    expect(text(find(root, '.panel'))).toContain('Outra pessoa alterou este registro.');
    await press('Recarregar versão atual');
    expect(port.get).toHaveBeenCalledTimes(2);
    expect(text(find(root, '.panel'))).not.toContain('Outra pessoa alterou este registro.');
  });

  it('reports a list or a person that could not be read', async () => {
    const failed = await render({
      list: async () => problem('unavailable', 'http.503'),
      roles: async () => problem('unavailable', 'http.503'),
    });
    expect(text(failed.root)).toContain('Serviço indisponível');
    await failed.press('Novo usuário');
    expect(text(find(failed.root, '.panel'))).toContain('Serviço indisponível');
    TestBed.resetTestingModule();

    const missing = await render({ get: async () => problem('not-found', 'not-found') });
    await missing.press('Ana Souza');
    expect(missing.root.querySelector('.panel')).toBeNull();
    expect(text(missing.root)).toContain('Registro não encontrado');
  });

  it('removes the second step of who lost the phone, with a reason', async () => {
    const { fixture, root, port, press } = await render({}, { ...ana, twoStepEnabled: true });
    await press('Ana Souza');
    expect(text(root)).toContain('Usa verificação em duas etapas');
    await press('Remover verificação em duas etapas');
    type(root, '#action-reason', 'Perdeu o celular ontem');
    await settle(fixture);
    await press('Remover');
    expect(port.removeTwoStep).toHaveBeenCalledWith(
      expect.objectContaining({ id: 'u1' }),
      'Perdeu o celular ontem',
    );
    expect(text(root)).toContain('Verificação em duas etapas removida.');
  });
});
