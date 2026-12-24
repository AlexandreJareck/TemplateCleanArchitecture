import { inject } from '@angular/core';
import type { CanActivateFn } from '@angular/router';
import { Router } from '@angular/router';
import { SessionFacade } from '../state/session.facade';

/** `undefined` when a session exists; otherwise where to go instead. */
async function withoutSession(session: SessionFacade, router: Router, url: string | undefined) {
  if (session.snapshot().status === 'checking') await session.restore();
  if (session.snapshot().status === 'authenticated') return undefined;
  // The session may still be valid: say what happened and keep the destination, instead of asking to sign in again.
  const kind = session.error()?.kind;
  if (kind === 'unavailable' || kind === 'rate-limited')
    return router.createUrlTree([kind === 'unavailable' ? '/unavailable' : '/busy'], {
      queryParams: url && url !== '/' ? { returnUrl: url } : {},
    });
  return router.parseUrl('/login?reason=expired');
}

/** A session is required, and a temporary password must be changed before anything else (USR-002). */
export const authenticatedGuard: CanActivateFn = async (_route, state) => {
  const session = inject(SessionFacade);
  const router = inject(Router);
  const elsewhere = await withoutSession(session, router, state.url);
  if (elsewhere) return elsewhere;
  return session.user()?.mustChangePassword ? router.parseUrl('/new-password') : true;
};

/** The new-password page exists only for people who still have a temporary one. */
export const temporaryPasswordGuard: CanActivateFn = async (_route, state) => {
  const session = inject(SessionFacade);
  const router = inject(Router);
  const elsewhere = await withoutSession(session, router, state.url);
  if (elsewhere) return elsewhere;
  return session.user()?.mustChangePassword ? true : router.parseUrl('/');
};

/** Requires `data.permission`, or any of `data.anyPermission` (resource-scoped reads such as REQ-011). */
export const permissionGuard: CanActivateFn = (route) => {
  const session = inject(SessionFacade);
  const permission = route.data['permission'];
  const anyPermission = route.data['anyPermission'];
  const allowed =
    (typeof permission === 'string' && session.can(permission)) ||
    (Array.isArray(anyPermission) &&
      anyPermission.some((value) => typeof value === 'string' && session.can(value)));
  return allowed ? true : inject(Router).parseUrl('/forbidden');
};
