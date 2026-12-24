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
import { NewPasswordPage } from './new-password.page';

const VALID = 'Synthetic#1';

async function render(outcome: 'changed' | 'refused' | 'signed-out' = 'changed') {
  const error = signal<ApplicationError | undefined>(undefined);
  const busy = signal(false);
  const changePassword = vi.fn(async () => outcome);
  const logout = vi.fn(async () => undefined);
  TestBed.configureTestingModule({
    imports: [NewPasswordPage],
    providers: [
      ...provideTestTransloco('pt-BR'),
      ...provideTestRoute(),
      { provide: SessionFacade, useValue: { error, busy, changePassword, logout } },
    ],
  });
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
  const fixture = TestBed.createComponent(NewPasswordPage);
  await settle(fixture);
  const root = fixture.nativeElement as HTMLElement;
  const fill = async (password: string, confirmation = password) => {
    type(root, '#newPassword', password);
    type(root, '#confirmation', confirmation);
    await settle(fixture);
  };
  return { fixture, root, error, changePassword, logout, navigate, fill };
}

describe('NewPasswordPage', () => {
  it('saves only a password that meets every rule and was repeated', async () => {
    const { fixture, root, changePassword, navigate, fill } = await render();
    const save = find<HTMLButtonElement>(root, 'button[type=submit]');
    expect(root.querySelectorAll('.rules .met')).toHaveLength(0);

    await fill('synthetic1');
    expect(root.querySelectorAll('.rules .met')).toHaveLength(3);
    expect(save.disabled).toBe(true);
    submit(root);
    expect(changePassword).not.toHaveBeenCalled();

    await fill(VALID, 'Synthetic#2');
    expect(text(root)).toContain('As duas senhas não são iguais.');
    expect(save.disabled).toBe(true);

    await fill(VALID);
    expect(text(root)).not.toContain('As duas senhas não são iguais.');
    submit(root);
    await settle(fixture);
    expect(changePassword).toHaveBeenCalledExactlyOnceWith(VALID);
    expect(navigate).toHaveBeenCalledWith('/');
  });

  it('explains that the temporary password cannot be kept', async () => {
    const { fixture, root, error, navigate, fill } = await render('refused');
    await fill(VALID);
    submit(root);
    error.set({ kind: 'validation', code: 'validation' });
    await settle(fixture);
    expect(text(root.querySelector('[role=alert]'))).toBe(
      'Escolha uma senha diferente da provisória.',
    );
    expect(navigate).not.toHaveBeenCalled();
  });

  it('returns to the sign-in when the session ended, or on request', async () => {
    const { fixture, root, logout, navigate, fill } = await render('signed-out');
    await fill(VALID);
    submit(root);
    await settle(fixture);
    expect(navigate).toHaveBeenLastCalledWith('/login?reason=expired');

    click(root, 'Sair');
    await settle(fixture);
    expect(logout).toHaveBeenCalled();
    expect(navigate).toHaveBeenLastCalledWith('/login');
  });
});
