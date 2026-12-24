import { Clipboard } from '@angular/cdk/clipboard';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  effect,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import {
  FEW_RECOVERY_CODES,
  groupKey,
  type TwoStepSetup,
  type TwoStepStatus,
} from '@application/access/two-step';
import type { ApplicationError } from '@application/common/application-error';
import type { Result } from '@application/common/result';
import { TranslocoPipe } from '@jsverse/transloco';
import { NgIcon, provideIcons } from '@ng-icons/core';
import { lucideCopy, lucideShieldCheck } from '@ng-icons/lucide';
import { HlmButton } from '@presentation/shared-ui/button';
import { HlmInput } from '@presentation/shared-ui/input';
import { ProblemFeedback } from '../shared/procurement-ui';
import { InstantPipe } from '../shared/display';
import { TWO_STEP_PORT } from '../state/ports';

/** What the page asks for now: the password or a first code to turn on, or a code for one of the two changes. */
type Step = 'password' | 'scan' | 'replace' | 'disable';

/**
 * Two-step sign-in of the signed-in person (SEC-013..015). The key and the recovery codes exist only in memory and
 * only while they are on screen.
 */
@Component({
  selector: 'app-account-security-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe, HlmButton, HlmInput, NgIcon, ProblemFeedback, InstantPipe],
  providers: [provideIcons({ lucideCopy, lucideShieldCheck })],
  templateUrl: './account-security.page.html',
  styleUrls: ['./data-pages.css', './account-security.page.css'],
})
export class AccountSecurityPage {
  private readonly port = inject(TWO_STEP_PORT);
  private readonly clipboard = inject(Clipboard);
  private readonly entry = viewChild<ElementRef<HTMLInputElement>>('entry');
  private readonly codesTitle = viewChild<ElementRef<HTMLElement>>('codesTitle');
  protected readonly status = signal<TwoStepStatus | undefined>(undefined);
  protected readonly step = signal<Step | undefined>(undefined);
  protected readonly setup = signal<TwoStepSetup | undefined>(undefined);
  protected readonly codes = signal<readonly string[]>([]);
  protected readonly value = signal('');
  protected readonly busy = signal(false);
  protected readonly copied = signal(false);
  protected readonly turnedOff = signal(false);
  protected readonly error = signal<ApplicationError | undefined>(undefined);
  protected readonly manualKey = computed(() => groupKey(this.setup()?.manualKey ?? ''));
  protected readonly fewCodes = computed(
    () => (this.status()?.recoveryCodesLeft ?? 0) <= FEW_RECOVERY_CODES,
  );

  constructor() {
    void this.load();
    // Each step replaces the previous one, so the focus follows what the person has to do or read next.
    effect(() => this.entry()?.nativeElement.focus());
    effect(() => this.codesTitle()?.nativeElement.focus());
  }

  async load() {
    this.error.set(undefined);
    const result = await this.port.status();
    if (result.ok) this.status.set(result.value);
    else this.error.set(result.error);
  }

  protected begin(step: Step | undefined) {
    this.step.set(step);
    this.value.set('');
    this.error.set(undefined);
    this.turnedOff.set(false);
    if (step !== 'scan') this.setup.set(undefined);
  }

  protected async submit(event: Event) {
    event.preventDefault();
    const value = this.value().trim();
    if (!value || this.busy()) return;
    switch (this.step()) {
      case 'password': {
        // A password may start or end with a space.
        const setup = await this.run(() => this.port.start(this.value()));
        if (!setup) return;
        this.setup.set(setup);
        this.begin('scan');
        return;
      }
      case 'scan':
        return this.show(await this.run(() => this.port.enable(value)));
      case 'replace':
        return this.show(await this.run(() => this.port.replaceRecoveryCodes(value)));
      case 'disable': {
        const done = await this.run(async () => {
          const result = await this.port.disable(value);
          return result.ok ? { ok: true, value: true } : result;
        });
        if (!done) return;
        this.begin(undefined);
        this.turnedOff.set(true);
        await this.load();
      }
    }
  }

  protected copy(text: string) {
    this.copied.set(this.clipboard.copy(text));
  }

  protected async finish() {
    this.codes.set([]);
    this.copied.set(false);
    await this.load();
  }

  private show(codes: readonly string[] | undefined) {
    if (!codes) return;
    this.begin(undefined);
    this.copied.set(false);
    this.codes.set(codes);
  }

  private async run<T>(operation: () => Promise<Result<T>>): Promise<T | undefined> {
    this.busy.set(true);
    this.error.set(undefined);
    const result = await operation();
    this.busy.set(false);
    if (result.ok) return result.value;
    this.error.set(result.error);
    return undefined;
  }
}
