import { Location } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import type { AccessLinkInfo } from '@application/access/access-links';
import type { ApplicationError } from '@application/common/application-error';
import { TranslocoPipe } from '@jsverse/transloco';
import { HlmButton } from '@presentation/shared-ui/button';
import { HlmInput } from '@presentation/shared-ui/input';
import { AuthLayout } from '../shared/auth-layout';
import { BrandLogo } from '../shared/brand-logo';
import { PasswordFields } from '../shared/password-fields';
import { ProblemFeedback } from '../shared/procurement-ui';
import { ACCESS_LINK_PORT } from '../state/ports';
import { SessionFacade } from '../state/session.facade';

/**
 * Chooses a password with the link of an e-mail (SEC-011). The token comes after `#`, which browsers never send to a
 * server, and leaves the address bar and the history at once; it is kept only in memory.
 */
@Component({
  selector: 'app-access-link-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    RouterLink,
    TranslocoPipe,
    HlmButton,
    HlmInput,
    AuthLayout,
    BrandLogo,
    PasswordFields,
    ProblemFeedback,
  ],
  templateUrl: './access-link.page.html',
  styleUrl: './auth-pages.css',
})
export class AccessLinkPage {
  private readonly port = inject(ACCESS_LINK_PORT);
  private readonly session = inject(SessionFacade);
  private readonly router = inject(Router);
  private readonly location = inject(Location);
  private token = '';
  protected readonly link = signal<AccessLinkInfo | undefined>(undefined);
  protected readonly invalid = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal<ApplicationError | undefined>(undefined);
  protected readonly password = signal('');
  /** Every rule is checked here first, so a refused value is the temporary password itself. */
  protected readonly reused = computed(() => this.error()?.kind === 'validation');

  constructor() {
    // A second link opened in the same tab only changes the fragment, so the page stays and reads it again.
    inject(ActivatedRoute)
      .fragment.pipe(takeUntilDestroyed())
      .subscribe((fragment) => {
        if (!fragment && this.token) return;
        this.token = fragment ?? '';
        this.location.replaceState('/access');
        void this.check();
      });
  }

  async check() {
    const token = this.token;
    this.link.set(undefined);
    this.error.set(undefined);
    this.invalid.set(!token);
    if (!token) return;
    const result = await this.port.check(token);
    if (token !== this.token) return; // a newer link owns the page
    if (result.ok) this.link.set(result.value);
    else this.refuse(result.error);
  }

  async submit(event: Event) {
    event.preventDefault();
    const info = this.link();
    const password = this.password();
    if (!info || !password || this.busy()) return;
    this.busy.set(true);
    this.error.set(undefined);
    const result = await this.port.redeem(this.token, password);
    const signedIn = result.ok && (await this.session.login(info.userName, password));
    this.busy.set(false);
    if (result.ok) await this.router.navigateByUrl(signedIn ? '/' : '/login');
    else this.refuse(result.error);
  }

  private refuse(error: ApplicationError) {
    // 410: used, replaced or expired. A malformed token is refused by validation before anything else.
    if (error.kind === 'gone' || (error.kind === 'validation' && !this.link())) {
      this.link.set(undefined);
      this.invalid.set(true);
    } else this.error.set(error);
  }
}
