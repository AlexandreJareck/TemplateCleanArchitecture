import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { HlmButton } from '@presentation/shared-ui/button';
import { AuthLayout } from '../shared/auth-layout';
import { BrandLogo } from '../shared/brand-logo';
import { PasswordFields } from '../shared/password-fields';
import { ProblemFeedback } from '../shared/procurement-ui';
import { SessionFacade } from '../state/session.facade';

/** First sign-in or after a reset: the temporary password is replaced before anything else (USR-002). */
@Component({
  selector: 'app-new-password-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe, HlmButton, AuthLayout, BrandLogo, PasswordFields, ProblemFeedback],
  templateUrl: './new-password.page.html',
  styleUrl: './auth-pages.css',
})
export class NewPasswordPage {
  protected readonly session = inject(SessionFacade);
  private readonly router = inject(Router);
  protected readonly password = signal('');
  /** Every rule is checked here first, so a refused value is the temporary password itself. */
  protected readonly reused = computed(() => this.session.error()?.kind === 'validation');

  async submit(event: Event) {
    event.preventDefault();
    if (!this.password() || this.session.busy()) return;
    const outcome = await this.session.changePassword(this.password());
    if (outcome === 'changed') await this.router.navigateByUrl('/');
    if (outcome === 'signed-out') await this.router.navigateByUrl('/login?reason=expired');
  }

  async leave() {
    await this.session.logout();
    await this.router.navigateByUrl('/login');
  }
}
