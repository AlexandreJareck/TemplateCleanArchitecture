import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import type { Result } from '@application/common/result';
import type { Page } from '@application/master-data/master-data';
import { TranslocoPipe } from '@jsverse/transloco';
import { HlmButton } from '@presentation/shared-ui/button';
import { statusTone } from './procurement-ui';

export interface FilterOption {
  /** Server filter value; empty means every record. */
  readonly value: string;
  readonly labelKey: string;
}

/** Server totals by filter value; a value whose request failed is absent, so its pill shows no number. */
export type FilterCounts = Readonly<Record<string, number>>;

/** Reads the total of each filter from a one-row page of the same list endpoint. */
export async function countByFilter(
  options: readonly FilterOption[],
  request: (value: string) => Promise<Result<Page<unknown>>>,
): Promise<FilterCounts> {
  const entries = await Promise.all(
    options.map(async ({ value }) => {
      const result = await request(value);
      return result.ok ? [[value, result.value.totalItems] as const] : [];
    }),
  );
  return Object.fromEntries(entries.flat());
}

/** Status filters of a list as pills with the server count of each one. */
@Component({
  selector: 'app-filter-pills',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe],
  template: `<div class="pills" role="group" [attr.aria-label]="label()">
    @for (option of options(); track option.value) {
      <button
        type="button"
        [attr.data-filter]="option.value || 'all'"
        [attr.aria-pressed]="option.value === value()"
        (click)="selected.emit(option.value)"
      >
        <span class="dot" [attr.data-tone]="tone(option.value)" aria-hidden="true"></span>
        {{ option.labelKey | transloco }}
        @if (counts()[option.value] !== undefined) {
          <span class="count">{{ counts()[option.value] }}</span>
        }
      </button>
    }
  </div>`,
  styles: [
    `
      .pills {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-2);
      }
      button {
        display: inline-flex;
        align-items: center;
        gap: var(--space-2);
        min-height: 2.75rem;
        padding: 0 var(--space-4);
        border: 1px solid var(--border);
        border-radius: 999px;
        background: var(--card);
        color: var(--foreground);
        font-size: 0.9375rem;
        font-weight: 600;
        cursor: pointer;
      }
      button:hover {
        border-color: var(--link);
      }
      button:focus-visible {
        outline: 3px solid var(--ring);
        outline-offset: 2px;
      }
      button[aria-pressed='true'] {
        border-color: var(--foreground);
        background: var(--foreground);
        color: var(--background);
      }
      .count {
        font-weight: 700;
      }
      .dot {
        width: 0.75rem;
        height: 0.75rem;
        border-radius: 50%;
        background: var(--status-neutral);
      }
      [data-tone='success'] {
        background: var(--status-success);
      }
      [data-tone='info'] {
        background: var(--status-info);
      }
      [data-tone='active'] {
        background: var(--status-active);
      }
      [data-tone='warning'] {
        background: var(--status-warning);
      }
      [data-tone='danger'] {
        background: var(--status-danger);
      }
      /* One scrolling row on a phone keeps the list near the top of the screen. */
      @media (max-width: 48rem) {
        .pills {
          flex-wrap: nowrap;
          overflow-x: auto;
          padding: 4px 4px var(--space-2);
          margin: -4px -4px 0;
        }
        button {
          flex: none;
        }
      }
    `,
  ],
})
export class FilterPills {
  readonly options = input.required<readonly FilterOption[]>();
  readonly value = input.required<string>();
  readonly counts = input<FilterCounts>({});
  readonly label = input.required<string>();
  readonly selected = output<string>();

  /** A filter that joins several statuses takes the colour of the first one. */
  protected tone(value: string) {
    return value ? statusTone(value.split(',')[0]!) : 'active';
  }
}

/** Position in a server-paged list with previous/next; hidden while there is nothing to page. */
@Component({
  selector: 'app-pager',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe, HlmButton],
  template: `@if (page().totalItems > 0) {
    <nav class="pager" [attr.aria-label]="'common.pagination' | transloco">
      <span>{{ 'common.range' | transloco: range() }}</span>
      @if (page().totalPages > 1) {
        <button
          hlmBtn
          variant="outline"
          type="button"
          [disabled]="page().page <= 1"
          (click)="moved.emit(-1)"
        >
          {{ 'common.previous' | transloco }}
        </button>
        <button
          hlmBtn
          variant="outline"
          type="button"
          [disabled]="page().page >= page().totalPages"
          (click)="moved.emit(1)"
        >
          {{ 'common.next' | transloco }}
        </button>
      }
    </nav>
  }`,
  styles: [
    `
      .pager {
        display: flex;
        align-items: center;
        gap: var(--space-2);
        margin-top: var(--space-4);
      }
      span {
        margin-inline-end: auto;
        color: var(--muted-foreground);
        font-size: 0.9375rem;
      }
    `,
  ],
})
export class Pager {
  readonly page = input.required<Page<unknown>>();
  readonly moved = output<number>();
  protected readonly range = computed(() => {
    const { page, pageSize, totalItems, items } = this.page();
    const from = (page - 1) * pageSize + 1;
    return { from, to: from + items.length - 1, total: totalItems };
  });
}
