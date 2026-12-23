import { inject } from '@angular/core';
import type { CanActivateFn } from '@angular/router';
import { Router } from '@angular/router';
import { SessionFacade } from '../state/session.facade';

export const authenticatedGuard: CanActivateFn = async (_route, state) => {
  const session = inject(SessionFacade);
  const router = inject(Router);
  if (session.snapshot().status === 'checking') await session.restore();
  if (session.snapshot().status === 'authenticated') return true;
  // The session may still be valid: say what happened and keep the destination, instead of asking to sign in again.
  const kind = session.error()?.kind;
  if (kind === 'unavailable' || kind === 'rate-limited')
    return router.createUrlTree([kind === 'unavailable' ? '/unavailable' : '/busy'], {
      queryParams: state.url && state.url !== '/' ? { returnUrl: state.url } : {},
    });
  return router.parseUrl('/login?reason=expired');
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
