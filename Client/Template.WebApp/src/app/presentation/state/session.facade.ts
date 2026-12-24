import { computed, inject, Injectable, signal } from '@angular/core';
import { hasPermission, SessionUseCases, type SessionSnapshot } from '@application/session/session';
import type { ApplicationError } from '@application/common/application-error';
import { SESSION_PORT } from './ports';

function isTemporary(error: ApplicationError) {
  return error.kind === 'unavailable' || error.kind === 'rate-limited';
}

@Injectable({ providedIn: 'root' })
export class SessionFacade {
  private readonly useCases = new SessionUseCases(inject(SESSION_PORT));
  readonly snapshot = signal<SessionSnapshot>({ status: 'checking' });
  readonly busy = signal(false);
  readonly error = signal<ApplicationError | undefined>(undefined);
  readonly user = computed(() => {
    const snapshot = this.snapshot();
    return snapshot.status === 'authenticated' ? snapshot.user : undefined;
  });

  async restore() {
    this.busy.set(true);
    const result = await this.useCases.restore();
    this.busy.set(false);
    this.snapshot.set(
      result.ok
        ? { status: 'authenticated', user: result.value }
        : isTemporary(result.error)
          ? { status: 'checking' } // unknown, so the next navigation asks again
          : {
              status: 'anonymous',
              reason: result.error.kind === 'not-authenticated' ? 'expired' : undefined,
            },
    );
    this.error.set(
      result.ok || result.error.kind === 'not-authenticated' ? undefined : result.error,
    );
  }

  async login(userName: string, password: string) {
    this.busy.set(true);
    this.error.set(undefined);
    const result = await this.useCases.login(userName, password);
    this.busy.set(false);
    if (result.ok) this.snapshot.set({ status: 'authenticated', user: result.value });
    else this.error.set(result.error);
    return result.ok;
  }

  /**
   * Changes the password and signs in again with it, because the change ends every session (SEC-006). `signed-out`
   * means the person must sign in again: the session had expired, or the new sign-in did not complete.
   */
  async changePassword(password: string): Promise<'changed' | 'refused' | 'signed-out'> {
    const user = this.user();
    if (!user) return 'signed-out';
    this.busy.set(true);
    this.error.set(undefined);
    const changed = await this.useCases.changePassword(password);
    this.busy.set(false);
    if (changed.ok && (await this.login(user.userName, password))) return 'changed';
    if (!changed.ok && changed.error.kind !== 'not-authenticated') {
      this.error.set(changed.error);
      return 'refused';
    }
    this.error.set(undefined);
    this.snapshot.set({ status: 'anonymous' });
    return 'signed-out';
  }

  async logout(all = false) {
    this.busy.set(true);
    await this.useCases.logout(all);
    this.busy.set(false);
    this.snapshot.set({ status: 'anonymous' });
  }

  can(permission: string) {
    return hasPermission(this.user(), permission);
  }
}
