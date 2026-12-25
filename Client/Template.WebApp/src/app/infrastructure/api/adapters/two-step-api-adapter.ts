import { inject, Injectable } from '@angular/core';
import type { TwoStepPort } from '@application/access/two-step';
import type { RecoveryCodesView } from '../generated/models/recoveryCodesView';
import { TwoStepService } from '../generated/two-step/two-step.service';
import { execute } from './user-administration-api-adapter';

const codes = (view: RecoveryCodesView) => view.recoveryCodes ?? [];

/** Generated-client adapter of two-step sign-in (`/api/v2/account/two-step`; SEC-013..015). */
@Injectable({ providedIn: 'root' })
export class TwoStepApiAdapter implements TwoStepPort {
  private readonly api = inject(TwoStepService);

  status(signal?: AbortSignal) {
    return execute(this.api.getApiV2AccountTwoStep(), signal, (view) => ({
      available: view.isAvailable ?? false,
      enabled: view.isEnabled ?? false,
      enabledAt: view.enabledAt ?? undefined,
      recoveryCodesLeft: view.recoveryCodesLeft ?? 0,
    }));
  }

  start(password: string, signal?: AbortSignal) {
    return execute(this.api.postApiV2AccountTwoStepSetup({ password }), signal, (view) => ({
      manualKey: view.manualKey ?? '',
      qrPath: view.qrPath ?? '',
      qrSize: view.qrSize ?? 0,
    }));
  }

  enable(code: string, signal?: AbortSignal) {
    return execute(this.api.postApiV2AccountTwoStepEnable({ code }), signal, codes);
  }

  replaceRecoveryCodes(code: string, signal?: AbortSignal) {
    return execute(this.api.postApiV2AccountTwoStepRecoveryCodes({ code }), signal, codes);
  }

  disable(code: string, signal?: AbortSignal) {
    return execute(this.api.postApiV2AccountTwoStepDisable({ code }), signal, () => undefined);
  }
}
