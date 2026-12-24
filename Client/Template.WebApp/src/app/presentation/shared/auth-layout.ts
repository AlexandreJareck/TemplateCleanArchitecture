import { ChangeDetectionStrategy, Component } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { NgIcon, provideIcons } from '@ng-icons/core';
import { lucideFileText, lucideScale, lucideShieldCheck } from '@ng-icons/lucide';

/** Full-page frame of the screens outside the shell: the brand panel (wide screens) beside the projected form. */
@Component({
  selector: 'app-auth-layout',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe, NgIcon],
  providers: [provideIcons({ lucideFileText, lucideScale, lucideShieldCheck })],
  templateUrl: './auth-layout.html',
  styleUrl: './auth-layout.css',
})
export class AuthLayout {}
