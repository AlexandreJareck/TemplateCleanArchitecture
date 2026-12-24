import type { Result } from '../common/result';

/** Whose link this is; the token itself never leaves the page and the request body. */
export interface AccessLinkInfo {
  readonly userName: string;
  /** The person never had a password of their own (USR-007); otherwise a forgotten one is replaced. */
  readonly firstAccess: boolean;
}

/** Links sent by e-mail to choose a password without signing in (SEC-011, SEC-012). */
export interface AccessLinkPort {
  /** Succeeds whether or not the account exists. */
  request(identifier: string, signal?: AbortSignal): Promise<Result<void>>;
  /** Does not use the link up. */
  check(token: string, signal?: AbortSignal): Promise<Result<AccessLinkInfo>>;
  redeem(token: string, password: string, signal?: AbortSignal): Promise<Result<void>>;
}
