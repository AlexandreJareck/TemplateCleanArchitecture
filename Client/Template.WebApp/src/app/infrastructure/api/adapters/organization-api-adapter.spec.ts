import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { OrganizationApiAdapter } from './organization-api-adapter';

describe('OrganizationApiAdapter', () => {
  let adapter: OrganizationApiAdapter;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    adapter = TestBed.inject(OrganizationApiAdapter);
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  const settings = () =>
    http.expectOne((request) => request.url.endsWith('/api/v2/organization-settings'));

  it('maps the settings and falls back to BRL', async () => {
    const complete = adapter.get();
    settings().flush({
      displayName: 'Demo',
      baseCurrency: 'USD',
      timeZone: 'America/Sao_Paulo',
      supportedCurrencies: ['USD'],
    });
    expect(await complete).toEqual({
      ok: true,
      value: {
        displayName: 'Demo',
        baseCurrency: 'USD',
        timeZone: 'America/Sao_Paulo',
        supportedCurrencies: ['USD'],
      },
    });

    const empty = adapter.get();
    settings().flush({});
    expect(await empty).toEqual({
      ok: true,
      value: { displayName: '', baseCurrency: 'BRL', timeZone: '', supportedCurrencies: [] },
    });
  });

  it('lists users with the user name as display fallback', async () => {
    const result = adapter.list({ page: 1, pageSize: 20, q: 'ana' });
    const request = http.expectOne((candidate) => candidate.url.endsWith('/api/v2/users'));
    expect(request.request.urlWithParams).toContain('q=ana');
    request.flush({ items: [{ userId: 'u1', userName: 'ana', displayName: '', isActive: true }] });
    expect(await result).toEqual({
      ok: true,
      value: [{ id: 'u1', userName: 'ana', displayName: 'ana', active: true }],
    });
  });

  it('maps a Problem Details answer and an aborted request to application errors', async () => {
    const forbidden = adapter.get();
    settings().flush(
      { code: 'auth.forbidden', status: 403 },
      { status: 403, statusText: 'Forbidden' },
    );
    expect(await forbidden).toMatchObject({
      ok: false,
      error: { kind: 'forbidden', code: 'auth.forbidden' },
    });

    const controller = new AbortController();
    const aborted = adapter.get(controller.signal);
    const pending = settings();
    controller.abort();
    expect(await aborted).toMatchObject({ ok: false, error: { kind: 'cancelled' } });
    expect(pending.cancelled).toBe(true);
  });
});
