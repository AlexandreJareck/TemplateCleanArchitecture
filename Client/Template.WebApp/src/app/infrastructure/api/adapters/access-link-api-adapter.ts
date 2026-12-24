import { inject, Injectable } from '@angular/core';
import type { AccessLinkPort } from '@application/access/access-links';
import { AccessLinksService } from '../generated/access-links/access-links.service';
import { execute } from './user-administration-api-adapter';

/** Generated-client adapter of access links (`/api/v2/auth/access-links`; SEC-011, SEC-012). */
@Injectable({ providedIn: 'root' })
export class AccessLinkApiAdapter implements AccessLinkPort {
  private readonly links = inject(AccessLinksService);

  request(identifier: string, signal?: AbortSignal) {
    return execute(this.links.postApiV2AuthAccessLinks({ identifier }), signal, () => undefined);
  }

  check(token: string, signal?: AbortSignal) {
    return execute(this.links.postApiV2AuthAccessLinksCheck({ token }), signal, (view) => ({
      userName: view.userName ?? '',
      firstAccess: view.purpose === 'FirstAccess',
    }));
  }

  redeem(token: string, password: string, signal?: AbortSignal) {
    return execute(
      this.links.postApiV2AuthAccessLinksRedeem({ token, password }),
      signal,
      () => undefined,
    );
  }
}
