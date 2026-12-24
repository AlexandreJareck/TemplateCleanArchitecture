import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { TwoStepApiAdapter } from './two-step-api-adapter';

const BASE = '/api/v2/account/two-step';

describe('TwoStepApiAdapter', () => {
  function setup() {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    return {
      adapter: TestBed.inject(TwoStepApiAdapter),
      http: TestBed.inject(HttpTestingController),
    };
  }

  it('reads the status and the setup, tolerating missing values', async () => {
    const { adapter, http } = setup();
    const status = adapter.status();
    http.expectOne(BASE).flush({
      isAvailable: true,
      isEnabled: true,
      enabledAt: '2026-12-24T12:00:00Z',
      recoveryCodesLeft: 9,
    });
    expect(await status).toEqual({
      ok: true,
      value: {
        available: true,
        enabled: true,
        enabledAt: '2026-12-24T12:00:00Z',
        recoveryCodesLeft: 9,
      },
    });

    const empty = adapter.status();
    http.expectOne(BASE).flush({});
    expect(await empty).toMatchObject({
      value: { available: false, enabled: false, recoveryCodesLeft: 0 },
    });

    const start = adapter.start('synthetic');
    const request = http.expectOne(`${BASE}/setup`);
    expect(request.request.body).toEqual({ password: 'synthetic' });
    request.flush({ manualKey: 'ABCD', uri: 'otpauth://x', qrPath: 'M0 0h1v1h-1z', qrSize: 41 });
    expect(await start).toEqual({
      ok: true,
      value: { manualKey: 'ABCD', qrPath: 'M0 0h1v1h-1z', qrSize: 41 },
    });
    const bare = adapter.start('synthetic');
    http.expectOne(`${BASE}/setup`).flush({});
    expect(await bare).toMatchObject({ value: { manualKey: '', qrPath: '', qrSize: 0 } });
  });

  it('sends the code of each operation and maps a refused one', async () => {
    const { adapter, http } = setup();
    const enable = adapter.enable('123456');
    const request = http.expectOne(`${BASE}/enable`);
    expect(request.request.body).toEqual({ code: '123456' });
    request.flush({ recoveryCodes: ['aaaaa-bbbbb'] });
    expect(await enable).toEqual({ ok: true, value: ['aaaaa-bbbbb'] });

    const replace = adapter.replaceRecoveryCodes('123456');
    http.expectOne(`${BASE}/recovery-codes`).flush({});
    expect(await replace).toEqual({ ok: true, value: [] });

    const disable = adapter.disable('000000');
    http
      .expectOne(`${BASE}/disable`)
      .flush({ code: 'auth.two-step-code-invalid' }, { status: 422, statusText: 'x' });
    expect(await disable).toMatchObject({
      ok: false,
      error: { kind: 'business-rule', code: 'auth.two-step-code-invalid' },
    });
  });
});
