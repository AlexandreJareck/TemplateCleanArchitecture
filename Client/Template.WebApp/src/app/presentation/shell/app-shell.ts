import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { NgIcon, provideIcons } from '@ng-icons/core';
import {
  lucideLogOut,
  lucideMenu,
  lucideMonitor,
  lucideMoon,
  lucideSun,
  lucideX,
} from '@ng-icons/lucide';
import { HlmButton } from '@presentation/shared-ui/button';
import { filter } from 'rxjs';
import { BrandLogo } from '../shared/brand-logo';
import { SessionFacade } from '../state/session.facade';
import { ThemeFacade } from '../state/theme.facade';
import { NAV_ICONS, NAVIGATION, QUICK_NAVIGATION, type NavGroup } from './navigation';

const pathOf = (url: string) => url.split(/[?#]/, 1)[0]!;
const isWithin = (path: string, route: string) =>
  path === route || (route !== '/' && path.startsWith(`${route}/`));

@Component({
  selector: 'app-shell',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    RouterOutlet,
    RouterLink,
    RouterLinkActive,
    TranslocoPipe,
    HlmButton,
    NgIcon,
    BrandLogo,
  ],
  providers: [
    provideIcons({
      ...NAV_ICONS,
      lucideLogOut,
      lucideMenu,
      lucideMonitor,
      lucideMoon,
      lucideSun,
      lucideX,
    }),
  ],
  templateUrl: './app-shell.html',
  styleUrl: './app-shell.css',
})
export class AppShell {
  protected readonly session = inject(SessionFacade);
  protected readonly theme = inject(ThemeFacade);
  private readonly router = inject(Router);
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);
  readonly open = signal(false);
  private readonly path = signal(pathOf(this.router.url));
  protected readonly groups = computed(() => {
    this.session.user();
    return NAVIGATION.map((group): NavGroup => ({
      ...group,
      items: group.items.filter(
        (item) => item.anyOf.length === 0 || item.anyOf.some((p) => this.session.can(p)),
      ),
    })).filter((group) => group.items.length > 0);
  });
  /** Bottom bar of a phone: the dashboard and up to three permitted sections; the menu keeps all of them. */
  protected readonly quickGroups = computed(() => {
    const groups = this.groups();
    const preferred = QUICK_NAVIGATION.flatMap((route) =>
      groups.filter((group) => group.routes[0] === route),
    );
    return [...groups.filter((group) => group.routes[0] === '/'), ...preferred.slice(0, 3)];
  });
  protected readonly activeGroup = computed(() =>
    this.groups().find((group) => group.routes.some((route) => isWithin(this.path(), route))),
  );
  /** Tabs of the current section: only on its own list pages; detail pages use the breadcrumb instead. */
  protected readonly sectionTabs = computed(() => {
    const items = this.activeGroup()?.items ?? [];
    return items.length > 1 && items.some((item) => item.link === this.path()) ? items : [];
  });
  protected readonly initials = computed(() =>
    (this.session.user()?.displayName ?? '')
      .split(/\s+/)
      .filter(Boolean)
      .slice(0, 2)
      .map((part) => part[0]!.toUpperCase())
      .join(''),
  );
  protected readonly themeIcon = computed(
    () =>
      ({ light: 'lucideSun', dark: 'lucideMoon', system: 'lucideMonitor' })[
        this.theme.preference()
      ],
  );
  constructor() {
    this.router.events
      .pipe(
        filter((event): event is NavigationEnd => event instanceof NavigationEnd),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe((event) => {
        this.path.set(pathOf(event.urlAfterRedirects));
        this.open.set(false);
        setTimeout(() => this.document.getElementById('main-content')?.focus());
      });
  }
  /**
   * Moves focus to the main content without changing the URL: a native `#main-content` fragment navigation reaches
   * the router as a late `hashchange` and could cancel the next in-app navigation (WCAG 2.4.1 behavior unchanged).
   */
  skipToContent(event: Event) {
    event.preventDefault();
    const main = this.document.getElementById('main-content');
    main?.focus();
    main?.scrollIntoView({ block: 'start' });
  }
  async logout(all = false) {
    await this.session.logout(all);
    await this.router.navigateByUrl('/login');
  }
}
