import type { Result } from '../common/result';
import type { Page } from '../master-data/master-data';

export interface UserSummary {
  readonly id: string;
  readonly userName: string;
  readonly displayName: string;
  readonly active: boolean;
  readonly roles: readonly string[];
}

export interface UserDetail extends UserSummary {
  readonly email: string;
  /** The person has not chosen a password of their own yet (USR-002, USR-007). */
  readonly mustChangePassword: boolean;
  /** Asks for a code of an authenticator app when signing in (SEC-013). */
  readonly twoStepEnabled: boolean;
  readonly version: string;
}

export interface UserQuery {
  readonly page: number;
  readonly pageSize: number;
  readonly q?: string;
  readonly active?: boolean;
  readonly role?: string;
}

export interface UserProfile {
  readonly displayName: string;
  readonly email: string;
}

export interface NewUser extends UserProfile {
  readonly userName: string;
  /** Without one, the person receives a link by e-mail to choose a password (USR-007). */
  readonly temporaryPassword?: string;
  readonly roles: readonly string[];
}

/** User administration (USR-001..006); the API restricts it to `access.users.manage`. */
export interface UserAdministrationPort {
  list(query: UserQuery, signal?: AbortSignal): Promise<Result<Page<UserSummary>>>;
  get(id: string, signal?: AbortSignal): Promise<Result<UserDetail>>;
  /** Names of the roles an administrator can give. */
  roles(signal?: AbortSignal): Promise<Result<readonly string[]>>;
  create(user: NewUser, signal?: AbortSignal): Promise<Result<UserDetail>>;
  updateProfile(
    user: UserDetail,
    profile: UserProfile,
    signal?: AbortSignal,
  ): Promise<Result<UserDetail>>;
  changeRoles(
    user: UserDetail,
    roles: readonly string[],
    signal?: AbortSignal,
  ): Promise<Result<UserDetail>>;
  changeActive(
    user: UserDetail,
    active: boolean,
    reason: string,
    signal?: AbortSignal,
  ): Promise<Result<UserDetail>>;
  /** Sends a link to choose a password; the current one keeps working until then (USR-007). */
  sendAccessLink(user: UserDetail, signal?: AbortSignal): Promise<Result<UserDetail>>;
  /** For who lost the phone and the recovery codes; ends the open sessions (USR-008). */
  removeTwoStep(
    user: UserDetail,
    reason: string,
    signal?: AbortSignal,
  ): Promise<Result<UserDetail>>;
  resetPassword(
    user: UserDetail,
    temporaryPassword: string,
    signal?: AbortSignal,
  ): Promise<Result<UserDetail>>;
}

export type PasswordRule = 'length' | 'upper' | 'lower' | 'digit' | 'symbol';

/** The server password rule, split so that each unmet part can be shown while typing; the API stays authoritative. */
export const PASSWORD_RULES: Readonly<Record<PasswordRule, RegExp>> = {
  length: /^.{8,}$/,
  upper: /[A-Z]/,
  lower: /[a-z]/,
  digit: /\d/,
  symbol: /[#$^+=!*()@%&]/,
};

export function unmetPasswordRules(password: string): readonly PasswordRule[] {
  return (Object.keys(PASSWORD_RULES) as PasswordRule[]).filter(
    (rule) => !PASSWORD_RULES[rule].test(password),
  );
}

export const USER_NAME_LENGTH = { min: 3, max: 100 } as const;

/** Without characters that are easily confused when somebody reads the password aloud (0/O, 1/l/I). */
const PASSWORD_ALPHABETS = [
  'ABCDEFGHJKLMNPQRSTUVWXYZ',
  'abcdefghijkmnopqrstuvwxyz',
  '23456789',
  '#$+=!*@%&',
] as const;
const PASSWORD_LENGTH = 16;

/**
 * A temporary password that meets every server rule. `randomBelow(n)` must return an unpredictable, uniformly
 * distributed integer in `[0, n)`; the caller supplies it because this layer has no browser API.
 */
export function createTemporaryPassword(randomBelow: (exclusiveMax: number) => number): string {
  const pick = (alphabet: string) => alphabet.charAt(randomBelow(alphabet.length));
  const everything = PASSWORD_ALPHABETS.join('');
  const characters = PASSWORD_ALPHABETS.map(pick);
  while (characters.length < PASSWORD_LENGTH) characters.push(pick(everything));
  for (let last = characters.length - 1; last > 0; last--) {
    const other = randomBelow(last + 1);
    [characters[last], characters[other]] = [characters[other]!, characters[last]!];
  }
  return characters.join('');
}
