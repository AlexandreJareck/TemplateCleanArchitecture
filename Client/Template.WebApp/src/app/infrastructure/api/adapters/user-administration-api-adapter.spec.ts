import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import type { UserDetail } from '@application/access/user-administration';
import { UserAdministrationApiAdapter } from './user-administration-api-adapter';

const user: UserDetail = {
  id: 'u1',
  userName: 'ana',
  displayName: 'Ana Souza',
  email: '',
  active: true,
  roles: ['Buyer'],
  mustChangePassword: true,
  twoStepEnabled: false,
  version: '42',
};
const view = {
  userId: 'u1',
  userName: 'ana',
  displayName: 'Ana Souza',
  email: null,
  isActive: true,
  roles: ['Buyer'],
  mustChangePassword: true,
  version: '42',
};

describe('UserAdministrationApiAdapter', () => {
  let adapter: UserAdministrationApiAdapter;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    adapter = TestBed.inject(UserAdministrationApiAdapter);
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  const expectOne = (method: string, path: string) =>
    http.expectOne((request) => request.method === method && request.url.endsWith(path));

  it('sends only the filters in use and maps the page', async () => {
    const all = adapter.list({ page: 1, pageSize: 20, q: '', role: '' });
    const plain = expectOne('GET', '/api/v2/users');
    expect(plain.request.params.keys().sort()).toEqual(['page', 'pageSize']);
    plain.flush({});
    expect(await all).toMatchObject({ ok: true, value: { items: [], totalItems: 0 } });

    const blocked = adapter.list({ page: 2, pageSize: 20, q: 'an', active: false, role: 'Buyer' });
    const filtered = expectOne('GET', '/api/v2/users');
    expect(filtered.request.params.get('isActive')).toBe('false');
    expect(filtered.request.params.get('role')).toBe('Buyer');
    filtered.flush({
      items: [{ userId: 'u2', userName: 'bia' }],
      page: 2,
      pageSize: 20,
      totalItems: 21,
      totalPages: 2,
    });
    expect(await blocked).toMatchObject({
      value: {
        items: [{ id: 'u2', userName: 'bia', displayName: 'bia', active: false, roles: [] }],
        totalPages: 2,
      },
    });
  });

  it('reads one user and the role names', async () => {
    const one = adapter.get('u1');
    expectOne('GET', '/api/v2/users/u1').flush(view);
    expect(await one).toEqual({ ok: true, value: user });

    const roles = adapter.roles();
    expectOne('GET', '/api/v2/roles').flush([{ name: 'Buyer', permissions: [] }, { name: null }]);
    expect(await roles).toEqual({ ok: true, value: ['Buyer'] });
  });

  it('creates without inventing an email', async () => {
    const created = adapter.create({
      userName: 'ana',
      displayName: 'Ana Souza',
      email: '',
      temporaryPassword: 'synthetic',
      roles: ['Buyer'],
    });
    const request = expectOne('POST', '/api/v2/users');
    expect(request.request.body).toEqual({
      userName: 'ana',
      displayName: 'Ana Souza',
      email: null,
      temporaryPassword: 'synthetic',
      roles: ['Buyer'],
    });
    request.flush(view);
    expect(await created).toEqual({ ok: true, value: user });
  });

  it.each([
    [
      'PUT',
      '',
      () => adapter.updateProfile(user, { displayName: 'Ana', email: 'a@b.test' }),
      { displayName: 'Ana', email: 'a@b.test' },
    ],
    ['PUT', '/roles', () => adapter.changeRoles(user, ['Auditor']), { roles: ['Auditor'] }],
    [
      'POST',
      '/deactivate',
      () => adapter.changeActive(user, false, 'Saiu da empresa'),
      { reason: 'Saiu da empresa' },
    ],
    ['POST', '/reactivate', () => adapter.changeActive(user, true, ''), { reason: null }],
    [
      'POST',
      '/reset-password',
      () => adapter.resetPassword(user, 'synthetic'),
      { temporaryPassword: 'synthetic' },
    ],
  ])('%s %s carries the version read', async (method, path, call, body) => {
    const result = call();
    const request = expectOne(method, `/api/v2/users/u1${path}`);
    expect(request.request.headers.get('If-Match')).toBe('"42"');
    expect(request.request.headers.has('Idempotency-Key')).toBe(/activate$/.test(path));
    expect(request.request.body).toEqual(body);
    request.flush(view);
    expect((await result).ok).toBe(true);
  });

  it('creates without a password and sends a link without a version', async () => {
    const created = adapter.create({ userName: 'ana', displayName: 'Ana', email: '', roles: [] });
    const first = expectOne('POST', '/api/v2/users');
    expect(first.request.body.temporaryPassword).toBeNull();
    first.flush(view);
    await created;

    const sent = adapter.sendAccessLink(user);
    const second = expectOne('POST', '/api/v2/users/u1/access-link');
    expect(second.request.headers.has('Idempotency-Key')).toBe(true);
    expect(second.request.headers.has('If-Match')).toBe(false);
    second.flush(view);
    expect(await sent).toEqual({ ok: true, value: user });
  });

  it('keeps the stable code of a refusal', async () => {
    const result = adapter.changeRoles(user, []);
    expectOne('PUT', '/api/v2/users/u1/roles').flush(
      { code: 'user.last-administrator' },
      { status: 422, statusText: 'Unprocessable' },
    );
    expect(await result).toMatchObject({
      ok: false,
      error: { kind: 'business-rule', code: 'user.last-administrator' },
    });
  });
});
