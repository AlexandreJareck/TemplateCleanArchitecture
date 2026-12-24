import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import type { ApplicationError } from '@application/common/application-error';
import { SessionFacade } from '../state/session.facade';
import {
  click,
  find,
  provideTestRoute,
  provideTestTransloco,
  settle,
  submit,
  text,
  type,
} from '../testing/presentation-test-kit';
import { LoginPage } from './login.page';

async function render(
  options: {
    accepted?: boolean;
    code?: boolean;
    query?: Record<string, string>;
    language?: 'pt-BR';
  } = {},
) {
  const error = signal<ApplicationError | undefined>(undefined);
  const busy = signal(false);
  const codeRequired = signal(options.code ?? false);
  const login = vi.fn(async () => options.accepted ?? true);
  const confirmCode = vi.fn(async (code: string) => code === '123456');
  const cancelCode = vi.fn(() => codeRequired.set(false));
  TestBed.configureTestingModule({
    imports: [LoginPage],
    providers: [
      ...provideTestTransloco(options.language),
      ...provideTestRoute({}, {}, options.query),
      {
        provide: SessionFacade,
        useValue: { error, busy, login, codeRequired, confirmCode, cancelCode },
      },
    ],
  });
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
  const fixture = TestBed.createComponent(LoginPage);
  await settle(fixture);
  const root = fixture.nativeElement as HTMLElement;
  return { fixture, root, error, busy, login, navigate, codeRequired, confirmCode };
}

describe('LoginPage', () => {
  it('signs in with the typed credentials and opens the dashboard', async () => {
    const { fixture, root, login, navigate } = await render();
    const enter = find<HTMLButtonElement>(root, 'button[type=submit]');
    expect(enter.disabled).toBe(true);
    submit(root);
    expect(login).not.toHaveBeenCalled();

    type(root, '#userName', 'demo.user');
    type(root, '#password', 'synthetic-value');
    await settle(fixture);
    expect(enter.disabled).toBe(false);
    submit(root);
    await settle(fixture);

    expect(login).toHaveBeenCalledWith('demo.user', 'synthetic-value');
    expect(navigate).toHaveBeenCalledWith('/');
  });

  it('stays on the page and shows the stable code and trace when the API rejects the sign-in', async () => {
    const { fixture, root, error, navigate } = await render({ accepted: false });
    type(root, '#userName', 'demo.user');
    type(root, '#password', 'wrong');
    await settle(fixture);
    submit(root);
    error.set({ kind: 'not-authenticated', code: 'session.invalid-credentials', traceId: 'T-1' });
    await settle(fixture);

    const alert = text(root.querySelector('[role=alert]'));
    expect(alert).toContain('session.invalid-credentials');
    expect(alert).toContain('T-1');
    expect(navigate).not.toHaveBeenCalled();
  });

  it('says in words that the user or password is wrong', async () => {
    const { fixture, root, error } = await render({ accepted: false, language: 'pt-BR' });
    error.set({ kind: 'not-authenticated', code: 'auth.invalid-credentials' });
    await settle(fixture);
    const alert = text(root.querySelector('[role=alert]'));
    expect(alert).toContain('Usuário ou senha inválidos.');
    expect(alert).not.toContain('auth.invalid-credentials');
  });

  it('asks for the code of the second step and clears the typed password', async () => {
    const { fixture, root, login, codeRequired, confirmCode, navigate } = await render({
      accepted: false,
    });
    type(root, '#userName', 'demo.user');
    type(root, '#password', 'synthetic-value');
    await settle(fixture);
    login.mockImplementation(async () => {
      codeRequired.set(true);
      return false;
    });
    submit(root);
    await settle(fixture);
    expect(root.querySelector('#password')).toBeNull();

    submit(root); // nothing typed yet
    expect(confirmCode).not.toHaveBeenCalled();
    type(root, '#code', '999999');
    await settle(fixture);
    submit(root);
    await settle(fixture);
    expect(find<HTMLInputElement>(root, '#code').value).toBe('');
    expect(document.activeElement).toBe(find(root, '#code'));
    expect(navigate).not.toHaveBeenCalled();

    type(root, '#code', ' 123456 ');
    await settle(fixture);
    submit(root);
    await settle(fixture);
    expect(confirmCode).toHaveBeenLastCalledWith('123456');
    expect(navigate).toHaveBeenCalledWith('/');
  });

  it('goes back from the code to an empty password', async () => {
    const { fixture, root } = await render({ code: true });
    click(root, 'auth.code.back');
    await settle(fixture);
    expect(find<HTMLInputElement>(root, '#password').value).toBe('');
  });

  it('explains an expired session and blocks a second submit while busy', async () => {
    const { fixture, root, busy } = await render({ query: { reason: 'expired' } });
    expect(text(root.querySelector('[role=status]'))).toBe('status.expired.body');
    type(root, '#userName', 'demo.user');
    type(root, '#password', 'synthetic-value');
    busy.set(true);
    await settle(fixture);
    expect(find<HTMLButtonElement>(root, 'button[type=submit]').disabled).toBe(true);
  });
});
