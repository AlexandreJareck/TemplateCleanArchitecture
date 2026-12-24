import { TestBed } from '@angular/core/testing';
import type { AccessLinkPort } from '@application/access/access-links';
import { success } from '@application/common/result';
import { ACCESS_LINK_PORT } from '../state/ports';
import {
  find,
  problem,
  provideTestRoute,
  provideTestTransloco,
  settle,
  submit,
  text,
  type,
} from '../testing/presentation-test-kit';
import { ForgotPasswordPage } from './forgot-password.page';

async function render(answer: AccessLinkPort['request']) {
  const request = vi.fn(answer);
  TestBed.configureTestingModule({
    imports: [ForgotPasswordPage],
    providers: [
      ...provideTestTransloco('pt-BR'),
      ...provideTestRoute(),
      { provide: ACCESS_LINK_PORT, useValue: { request } },
    ],
  });
  const fixture = TestBed.createComponent(ForgotPasswordPage);
  await settle(fixture);
  const root = fixture.nativeElement as HTMLElement;
  const ask = async (identifier: string) => {
    type(root, '#identifier', identifier);
    await settle(fixture);
    submit(root);
    await settle(fixture);
  };
  return { root, request, ask };
}

describe('ForgotPasswordPage', () => {
  it('answers without saying whether the account exists (SEC-012)', async () => {
    const { root, request, ask } = await render(async () => success(undefined));
    await ask('   ');
    expect(request).not.toHaveBeenCalled();

    await ask(' ana.souza ');
    expect(request).toHaveBeenCalledExactlyOnceWith('ana.souza');
    expect(text(root.querySelector('h1'))).toBe('Confira seu e-mail');
    expect(text(root)).toContain('Se a conta existir');
    expect(root.querySelector('#identifier')).toBeNull();
  });

  it('keeps the form when the installation sends no e-mails', async () => {
    const { root, ask } = await render(async () =>
      problem('unavailable', 'auth.access-link-unavailable'),
    );
    await ask('ana.souza');
    expect(text(root.querySelector('[role=alert]'))).toContain('não envia e-mails');
    expect(find<HTMLInputElement>(root, '#identifier').value).toBe('ana.souza');
  });
});
