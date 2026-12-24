import { ChangeDetectionStrategy, Component, computed, effect, model, signal } from '@angular/core';
import { form, FormField } from '@angular/forms/signals';
import {
  PASSWORD_RULES,
  unmetPasswordRules,
  type PasswordRule,
} from '@application/access/user-administration';
import { TranslocoPipe } from '@jsverse/transloco';
import { NgIcon, provideIcons } from '@ng-icons/core';
import { lucideCheck, lucideCircle } from '@ng-icons/lucide';
import { HlmInput } from '@presentation/shared-ui/input';

/** A new password typed twice, with the server rules checked while typing. */
@Component({
  selector: 'app-password-fields',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormField, TranslocoPipe, HlmInput, NgIcon],
  providers: [provideIcons({ lucideCheck, lucideCircle })],
  templateUrl: './password-fields.html',
  styleUrl: '../features/auth-pages.css',
  styles: `
    :host {
      display: grid;
      gap: var(--space-5);
    }
  `,
})
export class PasswordFields {
  /** The password once it meets every rule and was repeated; empty until then. */
  readonly value = model('');
  protected readonly rules = Object.keys(PASSWORD_RULES) as PasswordRule[];
  private readonly typed = signal({ password: '', confirmation: '' });
  protected readonly passwordForm = form(this.typed);
  protected readonly unmet = computed(() => unmetPasswordRules(this.typed().password));
  protected readonly different = computed(() => {
    const { password, confirmation } = this.typed();
    return confirmation !== '' && confirmation !== password;
  });

  constructor() {
    effect(() => {
      const { password, confirmation } = this.typed();
      this.value.set(this.unmet().length === 0 && confirmation === password ? password : '');
    });
  }
}
