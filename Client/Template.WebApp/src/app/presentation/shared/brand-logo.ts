import { ChangeDetectionStrategy, Component, input } from '@angular/core';

/** Fictitious Procurement Hub mark: a hexagon (hub) carrying an approval check. */
@Component({
  selector: 'app-brand-logo',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './brand-logo.html',
  styles: [
    `
      :host {
        display: inline-flex;
        align-items: center;
        gap: 0.625rem;
        color: inherit;
      }
      svg {
        flex: none;
      }
      .wordmark {
        display: grid;
        line-height: 1.05;
      }
      .name {
        font-weight: 700;
        letter-spacing: -0.01em;
      }
      .tagline {
        margin-top: 0.125rem;
        font-size: 0.75rem;
        font-weight: 400;
      }
    `,
  ],
})
export class BrandLogo {
  readonly size = input(36);
  readonly showWordmark = input(true);
  readonly showTagline = input(false);
}
