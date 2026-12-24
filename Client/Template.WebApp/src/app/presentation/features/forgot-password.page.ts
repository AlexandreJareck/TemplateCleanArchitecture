import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { form, FormField, maxLength, required } from '@angular/forms/signals';
import { RouterLink } from '@angular/router';
import type { ApplicationError } from '@application/common/application-error';
import { TranslocoPipe } from '@jsverse/transloco';
import { HlmButton } from '@presentation/shared-ui/button';
import { HlmInput } from '@presentation/shared-ui/input';
import { AuthLayout } from '../shared/auth-layout';
import { BrandLogo } from '../shared/brand-logo';
import { ProblemFeedback } from '../shared/procurement-ui';
import { ACCESS_LINK_PORT } from '../state/ports';

/** "I forgot my password" (SEC-012). The answer is the same whether or not the account exists. */
@Component({
  selector: 'app-forgot-password-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    FormField,
    RouterLink,
    TranslocoPipe,
    HlmButton,
    HlmInput,
    AuthLayout,
    BrandLogo,
    ProblemFeedback,
  ],
  templateUrl: './forgot-password.page.html',
  styleUrl: './auth-pages.css',
})
export class ForgotPasswordPage {
  private readonly port = inject(ACCESS_LINK_PORT);
  protected readonly sent = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal<ApplicationError | undefined>(undefined);
  private readonly model = signal({ identifier: '' });
  protected readonly requestForm = form(this.model, (path) => {
    required(path.identifier);
    maxLength(path.identifier, 256);
  });

  async submit(event: Event) {
    event.preventDefault();
    const identifier = this.model().identifier.trim();
    if (!identifier || this.requestForm().invalid() || this.busy() || this.sent()) return;
    this.busy.set(true);
    const result = await this.port.request(identifier);
    this.busy.set(false);
    this.error.set(result.ok ? undefined : result.error);
    this.sent.set(result.ok);
  }
}
