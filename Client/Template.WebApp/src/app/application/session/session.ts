import type { Result } from '../common/result';

export interface CurrentUser {
  readonly id: string;
  readonly userName: string;
  readonly displayName: string;
  readonly permissions: ReadonlySet<string>;
  /** USR-002: signed in with a temporary password; nothing is permitted until it is changed. */
  readonly mustChangePassword?: boolean;
}

export type SessionSnapshot =
  | { readonly status: 'checking' }
  | { readonly status: 'anonymous'; readonly reason?: 'expired' | 'revoked' }
  | { readonly status: 'authenticated'; readonly user: CurrentUser };

/** SEC-013: the password is right and the account also asks for a code. */
export const TWO_STEP_REQUIRED = 'auth.two-step-required';

export interface SessionPort {
  /** `code` is needed only after a first answer {@link TWO_STEP_REQUIRED}. */
  login(
    userName: string,
    password: string,
    code?: string,
    signal?: AbortSignal,
  ): Promise<Result<CurrentUser>>;
  restore(signal?: AbortSignal): Promise<Result<CurrentUser>>;
  /** Replaces the password of the signed-in user; the server then ends every session, this one included. */
  changePassword(password: string, signal?: AbortSignal): Promise<Result<void>>;
  logout(all: boolean, signal?: AbortSignal): Promise<Result<void>>;
}

export class SessionUseCases {
  constructor(private readonly port: SessionPort) {}

  login(userName: string, password: string, code?: string, signal?: AbortSignal) {
    return this.port.login(userName.trim(), password, code?.trim(), signal);
  }

  restore(signal?: AbortSignal) {
    return this.port.restore(signal);
  }

  changePassword(password: string, signal?: AbortSignal) {
    return this.port.changePassword(password, signal);
  }

  logout(all = false, signal?: AbortSignal) {
    return this.port.logout(all, signal);
  }
}

export function hasPermission(user: CurrentUser | undefined, permission: string): boolean {
  return user?.permissions.has(permission) ?? false;
}
