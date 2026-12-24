import type { Result } from '../common/result';

export interface TwoStepStatus {
  /** False when the installation has no key for it; an enabled account then cannot sign in either. */
  readonly available: boolean;
  readonly enabled: boolean;
  readonly enabledAt?: string;
  readonly recoveryCodesLeft: number;
}

/** What the authenticator app needs, shown only during the setup and never stored in the browser. */
export interface TwoStepSetup {
  readonly manualKey: string;
  /** SVG path of the QR code on a square of `qrSize` units, margin included. */
  readonly qrPath: string;
  readonly qrSize: number;
}

/** Two-step sign-in of the signed-in person (SEC-013..015). */
export interface TwoStepPort {
  status(signal?: AbortSignal): Promise<Result<TwoStepStatus>>;
  /** Asks for the password again; the account is protected only after `enable`. */
  start(password: string, signal?: AbortSignal): Promise<Result<TwoStepSetup>>;
  /** Answers the recovery codes, which the server never shows again. */
  enable(code: string, signal?: AbortSignal): Promise<Result<readonly string[]>>;
  replaceRecoveryCodes(code: string, signal?: AbortSignal): Promise<Result<readonly string[]>>;
  disable(code: string, signal?: AbortSignal): Promise<Result<void>>;
}

/** Below this many the person is told to create new ones. */
export const FEW_RECOVERY_CODES = 3;

/** The key in groups of four, as people type it; apps ignore the spaces. */
export function groupKey(key: string): string {
  return key.replace(/(.{4})(?=.)/g, '$1 ');
}
