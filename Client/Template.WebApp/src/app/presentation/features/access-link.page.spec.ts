import { Location } from '@angular/common';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router } from '@angular/router';
import type { AccessLinkInfo, AccessLinkPort } from '@application/access/access-links';
import { success } from '@application/common/result';
import { BehaviorSubject } from 'rxjs';
import { ACCESS_LINK_PORT } from '../state/ports';
import { SessionFacade } from '../state/session.facade';
import {
  click,
  deferred,
  find,
  problem,
  provideTestRoute,
  provideTestTransloco,
  settle,
  submit,
  text,
  type,
} from '../testing/presentation-test-kit';
import { AccessLinkPage } from './access-link.page';

const VALID = 'Synthetic#1';
type Check = Awaited<ReturnType<AccessLinkPort['check']>>;

async function render(
  options: { token?: string | null; signedIn?: boolean } & Partial<AccessLinkPort> = {},
) {
  const info: AccessLinkInfo = { userName: 'ana.souza', firstAccess: true };
  const check = vi.fn(options.check ?? (async () => success(info)));
  const redeem = vi.fn(options.redeem ?? (async () => success(undefined)));
  const login = vi.fn(async () => options.signedIn ?? true);
  const fragment = new BehaviorSubject<string | null>(
    options.token === undefined ? 'token-1' : options.token,
  );
  TestBed.configureTestingModule({
    imports: [AccessLinkPage],
    providers: [
      ...provideTestTransloco('pt-BR'),
      ...provideTestRoute(),
      { provide: ActivatedRoute, useValue: { fragment, snapshot: {} } },
      { provide: ACCESS_LINK_PORT, useValue: { check, redeem } },
      { provide: SessionFacade, useValue: { login } },
    ],
  });
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
  const replace = vi.spyOn(TestBed.inject(Location), 'replaceState');
  const fixture = TestBed.createComponent(AccessLinkPage);
  await settle(fixture);
  const root = fixture.nativeElement as HTMLElement;
  const save = async () => {
    type(root, '#newPassword', VALID);
    type(root, '#confirmation', VALID);
    await settle(fixture);
    submit(root);
    await settle(fixture);
  };
  return { fixture, root, fragment, check, redeem, login, navigate, replace, save };
}

describe('AccessLinkPage', () => {
  it('takes the token out of the address, saves the password and signs in', async () => {
    const { root, check, redeem, login, navigate, replace, save } = await render();
    expect(replace).toHaveBeenCalledWith('/access');
    expect(check).toHaveBeenCalledExactlyOnceWith('token-1');
    expect(text(root.querySelector('h1'))).toBe('Crie sua senha');
    expect(find<HTMLInputElement>(root, '#userName').value).toBe('ana.souza');
    expect(root.innerHTML).not.toContain('token-1');
    submit(root);
    expect(redeem).not.toHaveBeenCalled();

    await save();
    expect(redeem).toHaveBeenCalledExactlyOnceWith('token-1', VALID);
    expect(login).toHaveBeenCalledWith('ana.souza', VALID);
    expect(navigate).toHaveBeenCalledWith('/');
  });

  it('opens the sign-in when the password was saved but the sign-in failed', async () => {
    const { navigate, save } = await render({
      signedIn: false,
      check: async () => success({ userName: 'ana.souza', firstAccess: false }),
    });
    await save();
    expect(navigate).toHaveBeenCalledExactlyOnceWith('/login');
  });

  it.each([
    ['without a token', { token: null }],
    ['used or expired', { check: async () => problem('gone', 'auth.access-link-invalid') }],
    ['malformed', { check: async () => problem('validation', 'validation') }],
  ] as const)('offers another link when this one is %s', async (_, options) => {
    const { root } = await render(options);
    expect(text(root.querySelector('h1'))).toBe('Este link não funciona mais');
    expect(root.querySelector('a[href="/forgot-password"]')).not.toBeNull();
    expect(root.querySelector('#newPassword')).toBeNull();
  });

  it('tells a reused temporary password from a link used meanwhile', async () => {
    const refusals = [
      problem('validation', 'validation'),
      problem('gone', 'auth.access-link-invalid'),
    ];
    const { root, login, save } = await render({ redeem: async () => refusals.shift()! });
    await save();
    expect(text(root.querySelector('[role=alert]'))).toBe(
      'Escolha uma senha diferente da provisória.',
    );
    await save();
    expect(text(root.querySelector('h1'))).toBe('Este link não funciona mais');
    expect(login).not.toHaveBeenCalled();
  });

  it('checks again after a failure of the service', async () => {
    const answers: Check[] = [
      problem('unavailable', 'http.503'),
      success({ userName: 'ana.souza', firstAccess: false }),
    ];
    const { fixture, root } = await render({ check: async () => answers.shift()! });
    expect(text(root)).toContain('Serviço indisponível');
    click(root, 'Tentar novamente');
    await settle(fixture);
    expect(text(root.querySelector('h1'))).toBe('Escolha uma nova senha');
  });

  it('shows only the newest link opened in the same tab', async () => {
    const slow = deferred<Check>();
    const { fixture, root, fragment } = await render({
      check: (token) =>
        token === 'token-1'
          ? slow.promise
          : Promise.resolve(success({ userName: 'bia', firstAccess: false })),
    });
    fragment.next('token-2');
    slow.resolve(success({ userName: 'ana.souza', firstAccess: true }));
    await settle(fixture);
    fragment.next(null);
    await settle(fixture);
    expect(find<HTMLInputElement>(root, '#userName').value).toBe('bia');
  });
});
