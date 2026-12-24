import { TestBed } from '@angular/core/testing';
import type { SessionPort } from '@application/session/session';
import { SESSION_PORT } from './ports';
import { SessionFacade } from './session.facade';

describe('SessionFacade', () => {
  it('exposes effective permissions after restore', async () => {
    const port: SessionPort = {
      restore: async () => ({
        ok: true,
        value: {
          id: '1',
          userName: 'buyer',
          displayName: 'Buyer',
          permissions: new Set(['suppliers.read']),
        },
      }),
      login: async () => ({
        ok: false,
        error: { kind: 'not-authenticated', code: 'auth.invalid' },
      }),
      changePassword: async () => ({ ok: true, value: undefined }),
      logout: async () => ({ ok: true, value: undefined }),
    };
    TestBed.configureTestingModule({ providers: [{ provide: SESSION_PORT, useValue: port }] });
    const facade = TestBed.inject(SessionFacade);
    await facade.restore();
    expect(facade.can('suppliers.read')).toBe(true);
  });

  it.each([
    ['rate-limited', 'checking'],
    ['unavailable', 'checking'],
    ['not-authenticated', 'anonymous'],
  ] as const)('after a %s restore the session is %s', async (kind, status) => {
    const failed = { ok: false, error: { kind, code: 'synthetic' } } as const;
    const port: SessionPort = {
      restore: async () => failed,
      login: async () => failed,
      changePassword: async () => ({ ok: true, value: undefined }),
      logout: async () => ({ ok: true, value: undefined }),
    };
    TestBed.configureTestingModule({ providers: [{ provide: SESSION_PORT, useValue: port }] });
    const facade = TestBed.inject(SessionFacade);
    await facade.restore();
    expect(facade.snapshot().status).toBe(status);
  });

  const temporary = {
    id: '1',
    userName: 'ana',
    displayName: 'Ana',
    permissions: new Set<string>(),
    mustChangePassword: true,
  };
  async function change(
    changed: Awaited<ReturnType<SessionPort['changePassword']>>,
    signedIn = true,
  ) {
    const port: SessionPort = {
      restore: async () => ({ ok: true, value: temporary }),
      login: vi.fn<SessionPort['login']>(async () =>
        signedIn
          ? { ok: true, value: { ...temporary, mustChangePassword: false } }
          : { ok: false, error: { kind: 'unavailable', code: 'http.0' } },
      ),
      changePassword: vi.fn(async () => changed),
      logout: async () => ({ ok: true, value: undefined }),
    };
    TestBed.configureTestingModule({ providers: [{ provide: SESSION_PORT, useValue: port }] });
    const facade = TestBed.inject(SessionFacade);
    expect(await facade.changePassword('early')).toBe('signed-out');
    expect(port.changePassword).not.toHaveBeenCalled();
    await facade.restore();
    return { facade, port, outcome: await facade.changePassword('next') };
  }

  it('signs in again with the new password, because the change ends the session (SEC-006)', async () => {
    const { facade, port, outcome } = await change({ ok: true, value: undefined });
    expect(outcome).toBe('changed');
    expect(port.login).toHaveBeenCalledWith('ana', 'next', undefined, undefined);
    expect(facade.user()?.mustChangePassword).toBe(false);
  });

  it('keeps a sign-in open until the code arrives (SEC-013)', async () => {
    const login = vi.fn<SessionPort['login']>(async (_user, password, code) => {
      if (password !== 'right')
        return {
          ok: false,
          error: { kind: 'not-authenticated', code: 'auth.invalid-credentials' },
        };
      if (!code)
        return { ok: false, error: { kind: 'not-authenticated', code: 'auth.two-step-required' } };
      return code === '123456'
        ? { ok: true, value: temporary }
        : { ok: false, error: { kind: 'not-authenticated', code: 'auth.two-step-code-invalid' } };
    });
    const port = { login } as unknown as SessionPort;
    TestBed.configureTestingModule({ providers: [{ provide: SESSION_PORT, useValue: port }] });
    const facade = TestBed.inject(SessionFacade);

    expect(await facade.confirmCode('123456')).toBe(false);
    expect(await facade.login('ana', 'wrong')).toBe(false);
    expect(facade.codeRequired()).toBe(false);
    expect(await facade.login('ana', 'right')).toBe(false);
    expect(facade.codeRequired()).toBe(true);
    expect(facade.error()).toBeUndefined(); // nothing went wrong
    expect(await facade.confirmCode('000000')).toBe(false);
    expect(facade.codeRequired()).toBe(true);
    expect(facade.error()?.code).toBe('auth.two-step-code-invalid');
    facade.cancelCode();
    expect(facade.codeRequired()).toBe(false);
    expect(facade.error()).toBeUndefined();

    await facade.login('ana', 'right');
    expect(await facade.confirmCode(' 123456 ')).toBe(true);
    expect(login).toHaveBeenLastCalledWith('ana', 'right', '123456', undefined);
    expect(facade.codeRequired()).toBe(false);
    expect(facade.user()?.userName).toBe('ana');
  });

  it('keeps the session and the reason when the new password is refused', async () => {
    const { facade, port, outcome } = await change({
      ok: false,
      error: { kind: 'validation', code: 'validation' },
    });
    expect(outcome).toBe('refused');
    expect(facade.error()?.kind).toBe('validation');
    expect(facade.user()).toBeDefined();
    expect(port.login).not.toHaveBeenCalled();
  });

  it.each([
    [
      'the session had expired',
      { ok: false, error: { kind: 'not-authenticated', code: 'x' } },
      true,
    ],
    ['the new sign-in failed', { ok: true, value: undefined }, false],
  ] as const)('asks for a new sign-in when %s', async (_case, changed, signedIn) => {
    const { facade, outcome } = await change(changed, signedIn);
    expect(outcome).toBe('signed-out');
    expect(facade.snapshot().status).toBe('anonymous');
    expect(facade.error()).toBeUndefined();
  });
});
