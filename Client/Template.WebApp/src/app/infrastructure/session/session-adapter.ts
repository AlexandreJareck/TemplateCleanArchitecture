import { inject, Injectable } from '@angular/core';
import type { CurrentUser, SessionPort } from '@application/session/session';
import { failure, success } from '@application/common/result';
import { AccountService } from '../api/generated/account/account.service';
import { AuthSessionsService } from '../api/generated/auth-sessions/auth-sessions.service';
import { CurrentAccountService } from '../api/generated/current-account/current-account.service';
import type { CurrentUserDto } from '../api/generated/models/currentUserDto';
import { mapProblem } from '../http/problem-mapper';
import { AccessTokenStore } from './access-token-store';
import { HttpErrorResponse } from '@angular/common/http';
import {
  firstValueFrom,
  fromEvent,
  retry,
  shareReplay,
  takeUntil,
  throwError,
  timer,
  type Observable,
  finalize,
  tap,
} from 'rxjs';

/** SEC-004: the server answers this while another refresh of the same family is in flight; retry once. */
const REFRESH_IN_PROGRESS = 'auth.refresh-in-progress';
const REFRESH_RETRY_DELAY_MS = 500;

function isRefreshInProgress(error: unknown) {
  return (
    error instanceof HttpErrorResponse &&
    error.status === 409 &&
    (error.error as { code?: string } | null)?.code === REFRESH_IN_PROGRESS
  );
}

@Injectable({ providedIn: 'root' })
export class SessionAdapter implements SessionPort {
  private refreshInFlight?: Observable<unknown>;
  private readonly sessions = inject(AuthSessionsService);
  private readonly account = inject(CurrentAccountService);
  private readonly credentials = inject(AccountService);
  private readonly tokens = inject(AccessTokenStore);

  async login(userName: string, password: string, code?: string, signal?: AbortSignal) {
    try {
      const token = await firstValueFrom(
        this.cancel(this.sessions.postApiV2AuthSessions({ userName, password, code }), signal),
      );
      this.tokens.set(token.accessToken ?? undefined);
      return success(await this.current(signal));
    } catch (error) {
      this.tokens.clear();
      return failure<CurrentUser>(mapProblem(error, signal));
    }
  }

  async restore(signal?: AbortSignal) {
    try {
      await firstValueFrom(this.cancel(this.refresh(), signal));
      return success(await this.current(signal));
    } catch (error) {
      this.tokens.clear();
      return failure<CurrentUser>(mapProblem(error, signal));
    }
  }

  async changePassword(password: string, signal?: AbortSignal) {
    try {
      await firstValueFrom(
        this.cancel(
          this.credentials.putApiV2AccountChangePassword(
            { password, confirmPassword: password },
            'application/json',
          ),
          signal,
        ),
      );
      return success(undefined);
    } catch (error) {
      return failure<void>(mapProblem(error, signal));
    }
  }

  async logout(all: boolean, signal?: AbortSignal) {
    try {
      const request = all
        ? this.sessions.deleteApiV2AuthSessions()
        : this.sessions.deleteApiV2AuthSessionsCurrent();
      await firstValueFrom(this.cancel(request, signal), { defaultValue: undefined });
      this.tokens.clear();
      return success(undefined);
    } catch (error) {
      this.tokens.clear();
      return failure<void>(mapProblem(error, signal));
    }
  }

  refresh(): Observable<unknown> {
    if (!this.refreshInFlight) {
      this.refreshInFlight = this.sessions.postApiV2AuthSessionsRefresh().pipe(
        // A refresh started by a page that was reloaded meanwhile may still hold the family lock: retry once with
        // the current cookie (the server accepts it inside its reuse grace window) instead of ending the session.
        retry({
          count: 1,
          delay: (error: unknown) =>
            isRefreshInProgress(error) ? timer(REFRESH_RETRY_DELAY_MS) : throwError(() => error),
        }),
        tap((response) => this.tokens.set(response.accessToken ?? undefined)),
        finalize(() => {
          this.refreshInFlight = undefined;
        }),
        shareReplay({ bufferSize: 1, refCount: false }),
      );
    }
    return this.refreshInFlight;
  }

  private async current(signal?: AbortSignal): Promise<CurrentUser> {
    const dto = await firstValueFrom(this.cancel(this.account.getApiV2AccountMe(), signal));
    return mapUser(dto);
  }

  private cancel<T>(source: Observable<T>, signal?: AbortSignal) {
    return signal ? source.pipe(takeUntil(fromEvent(signal, 'abort'))) : source;
  }
}

function mapUser(dto: CurrentUserDto): CurrentUser {
  return {
    id: dto.userId ?? '',
    userName: dto.userName ?? '',
    displayName: dto.displayName ?? dto.userName ?? '',
    permissions: new Set(dto.permissions ?? []),
    mustChangePassword: dto.mustChangePassword ?? false,
  };
}
