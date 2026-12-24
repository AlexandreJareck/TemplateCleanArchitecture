import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { AccessLinkApiAdapter } from './access-link-api-adapter';

describe('AccessLinkApiAdapter', () => {
  let adapter: AccessLinkApiAdapter;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    adapter = TestBed.inject(AccessLinkApiAdapter);
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  it('sends the identifier, token and password only in bodies', async () => {
    const requested = adapter.request('ana');
    const first = http.expectOne('/api/v2/auth/access-links');
    expect(first.request.body).toEqual({ identifier: 'ana' });
    first.flush(null, { status: 202, statusText: 'Accepted' });
    expect((await requested).ok).toBe(true);

    const checked = adapter.check('token-1');
    const second = http.expectOne('/api/v2/auth/access-links/check');
    expect(second.request.body).toEqual({ token: 'token-1' });
    second.flush({ userName: 'ana', purpose: 'FirstAccess' });
    expect(await checked).toEqual({ ok: true, value: { userName: 'ana', firstAccess: true } });

    const redeemed = adapter.redeem('token-1', 'Synthetic#1');
    const third = http.expectOne('/api/v2/auth/access-links/redeem');
    expect(third.request.body).toEqual({ token: 'token-1', password: 'Synthetic#1' });
    third.flush({ code: 'auth.access-link-invalid' }, { status: 410, statusText: 'Gone' });
    expect(await redeemed).toMatchObject({
      ok: false,
      error: { kind: 'gone', code: 'auth.access-link-invalid' },
    });
  });
});
