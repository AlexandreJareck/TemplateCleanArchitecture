import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { form, FormField } from '@angular/forms/signals';
import { Router } from '@angular/router';
import {
  PASSWORD_RULES,
  unmetPasswordRules,
  type PasswordRule,
} from '@application/access/user-administration';
import { TranslocoPipe } from '@jsverse/transloco';
import { NgIcon, provideIcons } from '@ng-icons/core';
import { lucideCheck, lucideCircle } from '@ng-icons/lucide';
import { HlmButton } from '@presentation/shared-ui/button';
import { HlmInput } from '@presentation/shared-ui/input';
import { AuthLayout } from '../shared/auth-layout';
import { BrandLogo } from '../shared/brand-logo';
import { ProblemFeedback } from '../shared/procurement-ui';
import { SessionFacade } from '../state/session.facade';

/** First sign-in or after a reset: the temporary password is replaced before anything else (USR-002). */
@Component({
  selector: 'app-new-password-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    FormField,
    TranslocoPipe,
    HlmButton,
    HlmInput,
    NgIcon,
    AuthLayout,
    BrandLogo,
    ProblemFeedback,
  ],
  providers: [provideIcons({ lucideCheck, lucideCircle })],
  templateUrl: './new-password.page.html',
  styleUrl: './auth-pages.css',
})
export class NewPasswordPage {
  protected readonly session = inject(SessionFacade);
  private readonly router = inject(Router);
  protected readonly rules = Object.keys(PASSWORD_RULES) as PasswordRule[];
  readonly model = signal({ password: '', confirmation: '' });
  readonly passwordForm = form(this.model);
  protected readonly unmet = computed(() => unmetPasswordRules(this.model().password));
  protected readonly different = computed(() => {
    const { password, confirmation } = this.model();
    return confirmation !== '' && confirmation !== password;
  });
  protected readonly ready = computed(() => {
    const { password, confirmation } = this.model();
    return this.unmet().length === 0 && confirmation === password;
  });
  /** Every rule is checked here first, so a refused value is the temporary password itself. */
  protected readonly reused = computed(() => this.session.error()?.kind === 'validation');

  async submit(event: Event) {
    event.preventDefault();
    if (!this.ready() || this.session.busy()) return;
    const outcome = await this.session.changePassword(this.model().password);
    if (outcome === 'changed') await this.router.navigateByUrl('/');
    if (outcome === 'signed-out') await this.router.navigateByUrl('/login?reason=expired');
  }

  async leave() {
    await this.session.logout();
    await this.router.navigateByUrl('/login');
  }
}
