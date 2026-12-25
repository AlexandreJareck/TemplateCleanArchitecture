import { computed, inject, Injectable, signal } from '@angular/core';
import {
  hasPermission,
  SessionUseCases,
  TWO_STEP_REQUIRED,
  type SessionSnapshot,
} from '@application/session/session';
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
  private readonly awaitingCode = signal<{ userName: string; password: string } | undefined>(
    undefined,
  );
  /**
   * A sign-in stopped at the second step (SEC-013). Its password stays in memory until the code arrives or the person
   * gives up, so a sign-in that starts on another page can finish on the sign-in page.
   */
  readonly codeRequired = computed(() => this.awaitingCode() !== undefined);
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

  async login(userName: string, password: string, code?: string) {
    this.busy.set(true);
    this.error.set(undefined);
    const result = await this.useCases.login(userName, password, code);
    this.busy.set(false);
    if (result.ok) {
      this.awaitingCode.set(undefined);
      this.snapshot.set({ status: 'authenticated', user: result.value });
      return true;
    }
    if (result.error.code === TWO_STEP_REQUIRED) {
      this.awaitingCode.set({ userName, password });
      return false;
    }
    // The password stopped being valid between the two steps: start over.
    if (result.error.code === 'auth.invalid-credentials') this.awaitingCode.set(undefined);
    this.error.set(result.error);
    return false;
  }

  /** Finishes the sign-in with a code of the authenticator app or a recovery code. */
  async confirmCode(code: string) {
    const credentials = this.awaitingCode();
    return !!credentials && (await this.login(credentials.userName, credentials.password, code));
  }

  cancelCode() {
    this.awaitingCode.set(undefined);
    this.error.set(undefined);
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
