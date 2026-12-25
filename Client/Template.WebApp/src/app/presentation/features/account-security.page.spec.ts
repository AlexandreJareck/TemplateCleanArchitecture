import { Clipboard } from '@angular/cdk/clipboard';
import { TestBed } from '@angular/core/testing';
import type { TwoStepPort, TwoStepStatus } from '@application/access/two-step';
import { success } from '@application/common/result';
import { TWO_STEP_PORT } from '../state/ports';
import {
  action,
  click,
  find,
  problem,
  provideTestSession,
  provideTestTransloco,
  settle,
  submit,
  text,
  type,
} from '../testing/presentation-test-kit';
import { AccountSecurityPage } from './account-security.page';

const off: TwoStepStatus = { available: true, enabled: false, recoveryCodesLeft: 0 };
const on: TwoStepStatus = {
  available: true,
  enabled: true,
  enabledAt: '2026-12-24T12:00:00Z',
  recoveryCodesLeft: 9,
};
const CODES = ['aaaaa-bbbbb', 'ccccc-ddddd'];

async function render(status: TwoStepStatus, overrides: Partial<TwoStepPort> = {}) {
  const current = { status };
  const port = {
    status: vi.fn(async () => success(current.status)),
    start: vi.fn(async () =>
      success({ manualKey: 'ABCDEFGHIJ', qrPath: 'M4 4h7v1h-7z', qrSize: 45 }),
    ),
    enable: vi.fn(async () => success(CODES)),
    replaceRecoveryCodes: vi.fn(async () => success(CODES)),
    disable: vi.fn(async () => success(undefined)),
    ...overrides,
  };
  TestBed.configureTestingModule({
    imports: [AccountSecurityPage],
    providers: [
      ...provideTestTransloco('pt-BR'),
      ...provideTestSession([]),
      { provide: TWO_STEP_PORT, useValue: port },
    ],
  });
  const copy = vi.spyOn(TestBed.inject(Clipboard), 'copy').mockReturnValue(true);
  const fixture = TestBed.createComponent(AccountSecurityPage);
  await settle(fixture);
  const root = fixture.nativeElement as HTMLElement;
  const press = async (label: string) => {
    click(root, label);
    await settle(fixture);
  };
  const send = async (value: string) => {
    type(root, '#entry', value);
    await settle(fixture);
    submit(root);
    await settle(fixture);
  };
  return { current, root, port, copy, press, send };
}

describe('AccountSecurityPage', () => {
  it('turns the second step on: password, QR code, first code, recovery codes', async () => {
    const { current, root, port, copy, press, send } = await render(off);
    expect(text(root)).toContain('Sua conta depende só da senha.');
    await press('Ativar');
    submit(root);
    expect(port.start).not.toHaveBeenCalled();

    await send(' secret ');
    expect(port.start).toHaveBeenCalledWith(' secret ');
    expect(find(root, '.scan > svg path').getAttribute('d')).toBe('M4 4h7v1h-7z');
    expect(text(root.querySelector('.manual code'))).toBe('ABCD EFGH IJ');
    expect(find<HTMLInputElement>(root, '#entry').value).toBe('');
    await press('Copiar chave');
    expect(copy).toHaveBeenLastCalledWith('ABCDEFGHIJ');

    current.status = on;
    await send('123456');
    expect(port.enable).toHaveBeenCalledWith('123456');
    expect([...root.querySelectorAll('.codes li')].map(text)).toEqual(CODES);
    expect(root.querySelector('.scan > svg path')).toBeNull();
    await press('Copiar códigos');
    expect(copy).toHaveBeenLastCalledWith(CODES.join('\n'));

    await press('Já guardei');
    expect(text(root)).toContain('Códigos de recuperação restantes: 9.');
    expect(text(root)).not.toContain(CODES[0]);
  });

  it('says that the password is wrong and keeps the form', async () => {
    const { root, press, send } = await render(off, {
      start: async () => problem('validation', 'validation'),
    });
    await press('Ativar');
    await send('wrong');
    expect(text(root.querySelector('[role=alert]'))).toBe('Senha incorreta.');
    expect(root.querySelector('#entry')).not.toBeNull();
  });

  it('keeps the setup on screen when the first code is wrong', async () => {
    const { root, press, send } = await render(off, {
      enable: async () => problem('business-rule', 'auth.two-step-code-invalid'),
    });
    await press('Ativar');
    await send('secret');
    await send('000000');
    expect(text(root.querySelector('[role=alert]'))).toContain('Código errado, vencido');
    expect(root.querySelector('.scan > svg path')).not.toBeNull();
    await press('Cancelar');
    expect(root.querySelector('form')).toBeNull();
  });

  it('replaces the recovery codes and turns the second step off against a code', async () => {
    const { current, root, port, press, send } = await render({ ...on, recoveryCodesLeft: 2 });
    expect(text(root)).toContain('Gere novos antes que acabem.');
    await press('Gerar novos códigos de recuperação');
    await send('ccccc-ddddd');
    expect(port.replaceRecoveryCodes).toHaveBeenCalledWith('ccccc-ddddd');
    await press('Já guardei');

    await press('Desativar');
    current.status = off;
    await send('123456');
    expect(port.disable).toHaveBeenCalledWith('123456');
    expect(text(root.querySelector('[role=status]'))).toContain('desativada');
    expect(action(root, 'Ativar')).toBeDefined();
  });

  it('shows a refused code of a change without leaving the form', async () => {
    const { root, press, send } = await render(on, {
      disable: async () => problem('rate-limited', 'auth.two-step-locked'),
    });
    await press('Desativar');
    await send('123456');
    expect(text(root.querySelector('[role=alert]'))).toContain('Aguarde 15 minutos');
    expect(root.querySelector('#entry')).not.toBeNull();
  });

  it('explains an installation without the feature and retries a failed read', async () => {
    const first = await render({ available: false, enabled: false, recoveryCodesLeft: 0 });
    expect(text(first.root)).toContain('Ainda não configurada nesta instalação.');
    expect(first.root.querySelector('button')).toBeNull();

    TestBed.resetTestingModule();
    const status = vi
      .fn<TwoStepPort['status']>()
      .mockResolvedValueOnce(problem('unavailable', 'http.0'))
      .mockResolvedValue(success(on));
    const second = await render(on, { status });
    expect(second.root.querySelector('[role=alert]')).not.toBeNull();
    await second.press('Tentar novamente');
    expect(text(second.root)).toContain('Ativada em');
  });
});
