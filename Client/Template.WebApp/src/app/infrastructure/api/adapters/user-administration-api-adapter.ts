import { inject, Injectable } from '@angular/core';
import type {
  NewUser,
  UserAdministrationPort,
  UserDetail,
  UserProfile,
  UserQuery,
  UserSummary,
} from '@application/access/user-administration';
import { failure, success, type Result } from '@application/common/result';
import { firstValueFrom, fromEvent, takeUntil, type Observable } from 'rxjs';
import type { UserListItem } from '../generated/models/userListItem';
import type { UserView } from '../generated/models/userView';
import { RolesService } from '../generated/roles/roles.service';
import { UsersService } from '../generated/users/users.service';
import { mapProblem } from '../../http/problem-mapper';
import { mapPage } from './procurement-api-adapter';

/** Generated-client adapter of user administration (`/api/v2/users`, `/api/v2/roles`; USR-001..006). */
@Injectable({ providedIn: 'root' })
export class UserAdministrationApiAdapter implements UserAdministrationPort {
  private readonly users = inject(UsersService);
  private readonly roleList = inject(RolesService);

  list(query: UserQuery, signal?: AbortSignal) {
    return execute(
      this.users.getApiV2Users({
        page: query.page,
        pageSize: query.pageSize,
        q: query.q || undefined,
        isActive: query.active,
        role: query.role || undefined,
      }),
      signal,
      (value) => mapPage(value, mapSummary),
    );
  }

  get(id: string, signal?: AbortSignal) {
    return execute(this.users.getApiV2UsersId(id), signal, mapDetail);
  }

  roles(signal?: AbortSignal) {
    return execute(this.roleList.getApiV2Roles(), signal, (value) =>
      value.flatMap((role) => (role.name ? [role.name] : [])),
    );
  }

  create(user: NewUser, signal?: AbortSignal) {
    return execute(
      this.users.postApiV2Users({
        userName: user.userName,
        displayName: user.displayName,
        email: user.email || null,
        temporaryPassword: user.temporaryPassword ?? null,
        roles: [...user.roles],
      }),
      signal,
      mapDetail,
    );
  }

  updateProfile(user: UserDetail, profile: UserProfile, signal?: AbortSignal) {
    return execute(
      this.users.putApiV2UsersId(
        user.id,
        { displayName: profile.displayName, email: profile.email || null },
        { headers: ifMatch(user) },
      ),
      signal,
      mapDetail,
    );
  }

  changeRoles(user: UserDetail, roles: readonly string[], signal?: AbortSignal) {
    return execute(
      this.users.putApiV2UsersIdRoles(user.id, { roles: [...roles] }, { headers: ifMatch(user) }),
      signal,
      mapDetail,
    );
  }

  changeActive(user: UserDetail, active: boolean, reason: string, signal?: AbortSignal) {
    const options = { headers: { ...ifMatch(user), 'Idempotency-Key': crypto.randomUUID() } };
    const body = { reason: reason || null };
    return execute(
      active
        ? this.users.postApiV2UsersIdReactivate(user.id, body, options)
        : this.users.postApiV2UsersIdDeactivate(user.id, body, options),
      signal,
      mapDetail,
    );
  }

  sendAccessLink(user: UserDetail, signal?: AbortSignal) {
    return execute(
      this.users.postApiV2UsersIdAccessLink(user.id, {
        headers: { 'Idempotency-Key': crypto.randomUUID() },
      }),
      signal,
      mapDetail,
    );
  }

  removeTwoStep(user: UserDetail, reason: string, signal?: AbortSignal) {
    return execute(
      this.users.postApiV2UsersIdRemoveTwoStep(
        user.id,
        { reason },
        { headers: { ...ifMatch(user), 'Idempotency-Key': crypto.randomUUID() } },
      ),
      signal,
      mapDetail,
    );
  }

  resetPassword(user: UserDetail, temporaryPassword: string, signal?: AbortSignal) {
    return execute(
      this.users.postApiV2UsersIdResetPassword(
        user.id,
        { temporaryPassword },
        { headers: ifMatch(user) },
      ),
      signal,
      mapDetail,
    );
  }
}

function ifMatch(user: UserDetail) {
  return { 'If-Match': `"${user.version}"` };
}

function mapSummary(value: UserListItem): UserSummary {
  return {
    id: value.userId ?? '',
    userName: value.userName ?? '',
    displayName: value.displayName || value.userName || '',
    active: value.isActive ?? false,
    roles: value.roles ?? [],
  };
}

function mapDetail(value: UserView): UserDetail {
  return {
    ...mapSummary(value),
    email: value.email ?? '',
    mustChangePassword: value.mustChangePassword ?? false,
    twoStepEnabled: value.twoStepEnabled ?? false,
    version: value.version ?? '',
  };
}

export async function execute<T, U>(
  source: Observable<T>,
  signal: AbortSignal | undefined,
  map: (value: T) => U,
): Promise<Result<U>> {
  try {
    const bounded = signal ? source.pipe(takeUntil(fromEvent(signal, 'abort'))) : source;
    return success(map(await firstValueFrom(bounded)));
  } catch (error) {
    return failure<U>(mapProblem(error, signal));
  }
}
