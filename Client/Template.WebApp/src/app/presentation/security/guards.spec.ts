import { computed, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import {
  provideRouter,
  Router,
  type ActivatedRouteSnapshot,
  type RouterStateSnapshot,
} from '@angular/router';
import type { ApplicationError } from '@application/common/application-error';
import type { SessionSnapshot } from '@application/session/session';
import { describe, expect, it, vi } from 'vitest';
import { SessionFacade } from '../state/session.facade';
import { authenticatedGuard, permissionGuard, temporaryPasswordGuard } from './guards';

function setup(snapshot: SessionSnapshot, error?: ApplicationError, allowed = false) {
  const facade = {
    snapshot: signal(snapshot),
    user: computed(() => (snapshot.status === 'authenticated' ? snapshot.user : undefined)),
    error: signal(error),
    restore: vi.fn(),
    can: vi.fn((permission: string) => allowed && permission.length > 0),
  };
  TestBed.configureTestingModule({
    providers: [provideRouter([]), { provide: SessionFacade, useValue: facade }],
  });
  return facade;
}

describe('route guards', () => {
  it.each([
    [true, '/new-password', true],
    [false, true, '/'],
  ])('with a temporary password = %s: pages %s, new password %s', async (must, pages, change) => {
    const user = { id: '1', userName: 'u', displayName: 'U', permissions: new Set<string>() };
    setup({ status: 'authenticated', user: { ...user, mustChangePassword: must } });
    const run = (guard: typeof authenticatedGuard) =>
      TestBed.runInInjectionContext(() =>
        guard({} as ActivatedRouteSnapshot, { url: '/users' } as RouterStateSnapshot),
      );
    expect(String(await run(authenticatedGuard))).toBe(String(pages));
    expect(String(await run(temporaryPasswordGuard))).toBe(String(change));
  });

  it('asks for a sign-in before the new password page', async () => {
    setup({ status: 'anonymous' });
    const result = await TestBed.runInInjectionContext(() =>
      temporaryPasswordGuard({} as ActivatedRouteSnapshot, {} as RouterStateSnapshot),
    );
    expect(String(result)).toBe('/login?reason=expired');
  });

  it('routes an unavailable bootstrap to the dedicated experience', async () => {
    setup({ status: 'anonymous' }, { kind: 'unavailable', code: 'http.0' });
    const result = await TestBed.runInInjectionContext(() =>
      authenticatedGuard({} as ActivatedRouteSnapshot, {} as RouterStateSnapshot),
    );
    expect(result?.toString()).toBe('/unavailable');
  });

  it('explains a refresh limit and keeps the destination instead of asking to sign in', async () => {
    setup({ status: 'checking' }, { kind: 'rate-limited', code: 'auth.rate-limited' });
    const result = await TestBed.runInInjectionContext(() =>
      authenticatedGuard(
        {} as ActivatedRouteSnapshot,
        { url: '/requisitions/7' } as RouterStateSnapshot,
      ),
    );
    expect(result?.toString()).toBe('/busy?returnUrl=%2Frequisitions%2F7');
  });

  it('routes an expired anonymous session to login with context', async () => {
    setup({ status: 'anonymous', reason: 'expired' });
    const result = await TestBed.runInInjectionContext(() =>
      authenticatedGuard({} as ActivatedRouteSnapshot, {} as RouterStateSnapshot),
    );
    expect(result?.toString()).toBe('/login?reason=expired');
  });

  it('keeps permission navigation client-side while denying absent capabilities', () => {
    setup({
      status: 'authenticated',
      user: { id: '1', userName: 'u', displayName: 'U', permissions: new Set() },
    });
    const route = { data: { permission: 'catalog.read' } } as unknown as ActivatedRouteSnapshot;
    const result = TestBed.runInInjectionContext(() =>
      permissionGuard(route, {} as RouterStateSnapshot),
    );
    expect(result?.toString()).toBe('/forbidden');
    expect(TestBed.inject(Router)).toBeTruthy();
  });

  it('accepts any of the listed permissions for resource-scoped reads (REQ-011)', () => {
    const facade = setup({ status: 'anonymous' });
    facade.can.mockImplementation((permission: string) => permission === 'requisitions.read-all');
    const route = {
      data: { anyPermission: ['requisitions.read-team', 'requisitions.read-all'] },
    } as unknown as ActivatedRouteSnapshot;
    const result = TestBed.runInInjectionContext(() =>
      permissionGuard(route, {} as RouterStateSnapshot),
    );
    expect(result).toBe(true);
  });
});
