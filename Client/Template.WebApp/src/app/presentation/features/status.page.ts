import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';

@Component({
  selector: 'app-status-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, TranslocoPipe],
  templateUrl: './status.page.html',
  styles: [
    `
      .status {
        max-width: 40rem;
        margin: 10vh auto;
        padding: var(--space-8);
        text-align: center;
      }
    `,
  ],
})
export class StatusPage {
  private readonly route = inject(ActivatedRoute).snapshot;
  private readonly returnUrl = this.route.queryParamMap.get('returnUrl');
  protected readonly key = this.route.data['key'] as string;
  protected readonly canRetry = this.key !== 'status.forbidden';
  /** Always inside the application: anything but an absolute path goes home. */
  protected readonly target = inject(Router).parseUrl(
    this.returnUrl && /^\/(?![/\\])/.test(this.returnUrl) ? this.returnUrl : '/',
  );
}
