import {
  ChangeDetectionStrategy,
  Component,
  effect,
  type ElementRef,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { form, FormField, required } from '@angular/forms/signals';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HlmButton } from '@presentation/shared-ui/button';
import { HlmInput } from '@presentation/shared-ui/input';
import { AuthLayout } from '../shared/auth-layout';
import { BrandLogo } from '../shared/brand-logo';
import { SessionFacade } from '../state/session.facade';

@Component({
  selector: 'app-login-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormField, RouterLink, TranslocoPipe, HlmButton, HlmInput, AuthLayout, BrandLogo],
  templateUrl: './login.page.html',
  styleUrl: './auth-pages.css',
})
export class LoginPage {
  protected readonly session = inject(SessionFacade);
  private readonly router = inject(Router);
  private readonly transloco = inject(TranslocoService);
  private readonly route = inject(ActivatedRoute);
  protected readonly expired = this.route.snapshot.queryParamMap.get('reason') === 'expired';
  private readonly codeInput = viewChild<ElementRef<HTMLInputElement>>('codeInput');
  readonly model = signal({ userName: '', password: '' });
  readonly loginForm = form(this.model, (path) => {
    required(path.userName);
    required(path.password);
  });

  protected readonly code = signal('');

  constructor() {
    // The code replaces the password on the same page, so the focus goes with it.
    effect(() => this.codeInput()?.nativeElement.focus());
  }

  /** The sentence of a known refusal; an unknown one keeps its stable code for support. */
  protected message(code: string) {
    const key = `problems.codes.${code}`;
    const text = this.transloco.translate(key);
    return text === key ? code : text;
  }

  async submit(event: Event) {
    event.preventDefault();
    if (this.session.codeRequired()) return this.confirm();
    if (this.loginForm().invalid()) return;
    const value = this.model();
    if (await this.session.login(value.userName, value.password))
      await this.router.navigateByUrl('/');
    else if (this.session.codeRequired()) this.forgetPassword();
  }

  protected back() {
    this.code.set('');
    this.session.cancelCode();
  }

  private async confirm() {
    const code = this.code().trim();
    if (!code || this.session.busy()) return;
    if (await this.session.confirmCode(code)) await this.router.navigateByUrl('/');
    else {
      this.code.set('');
      this.codeInput()?.nativeElement.focus();
    }
  }

  private forgetPassword() {
    this.model.update((value) => ({ ...value, password: '' }));
  }
}
