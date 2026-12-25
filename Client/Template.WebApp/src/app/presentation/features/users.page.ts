import { Clipboard } from '@angular/cdk/clipboard';
import { NgTemplateOutlet } from '@angular/common';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  inject,
  Injector,
  signal,
  viewChild,
} from '@angular/core';
import { email, form, FormField, maxLength, minLength, required } from '@angular/forms/signals';
import {
  createTemporaryPassword,
  USER_NAME_LENGTH,
  type UserDetail,
  type UserSummary,
} from '@application/access/user-administration';
import type { ApplicationError } from '@application/common/application-error';
import type { Result } from '@application/common/result';
import type { Page } from '@application/master-data/master-data';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { NgIcon, provideIcons } from '@ng-icons/core';
import { lucideCopy, lucideKeyRound, lucideMail, lucidePlus, lucideSearch } from '@ng-icons/lucide';
import { HlmButton } from '@presentation/shared-ui/button';
import { HlmInput } from '@presentation/shared-ui/input';
import { HlmNativeSelectImports } from '@presentation/shared-ui/native-select';
import { HlmTableImports } from '@presentation/shared-ui/table';
import { ActionConfirmation, type ActionConfirmationRequest } from '../shared/action-confirmation';
import { FormDrawer } from '../shared/form-drawer';
import {
  countByFilter,
  FilterPills,
  Pager,
  type FilterCounts,
  type FilterOption,
} from '../shared/list-controls';
import { ProblemFeedback, StatusBadge } from '../shared/procurement-ui';
import { USER_ADMINISTRATION_PORT } from '../state/ports';
import { SessionFacade } from '../state/session.facade';

const FILTERS: readonly FilterOption[] = [
  { value: '', labelKey: 'common.any' },
  { value: 'Active', labelKey: 'users.filters.active' },
  { value: 'Blocked', labelKey: 'users.filters.blocked' },
];
const activeFlag = (status: string) => (status === '' ? undefined : status === 'Active');

/** Uniform integer in `[0, exclusiveMax)` from the browser's cryptographic generator (rejection sampling). */
function randomBelow(exclusiveMax: number) {
  const limit = 256 - (256 % exclusiveMax);
  const sample = new Uint8Array(1);
  do crypto.getRandomValues(sample);
  while (sample[0]! >= limit);
  return sample[0]! % exclusiveMax;
}

type AccessAction = 'block' | 'unblock' | 'reset' | 'link' | 'twoStep';
/** How a new person gets in: a link by e-mail (USR-007) or a password handed over in person (USR-002). */
type FirstAccess = 'link' | 'password';

/**
 * User administration (USR-001..006). The API requires `access.users.manage` and protects the administrator's own
 * access and the last administrator. Temporary passwords are generated here, shown once and never stored.
 */
@Component({
  selector: 'app-users-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    ...HlmNativeSelectImports,
    ...HlmTableImports,
    ActionConfirmation,
    FilterPills,
    FormDrawer,
    FormField,
    HlmButton,
    HlmInput,
    NgIcon,
    NgTemplateOutlet,
    Pager,
    ProblemFeedback,
    StatusBadge,
    TranslocoPipe,
  ],
  providers: [provideIcons({ lucideCopy, lucideKeyRound, lucideMail, lucidePlus, lucideSearch })],
  templateUrl: './users.page.html',
  styleUrls: ['./data-pages.css', './list-pages.css', './users.page.css'],
})
export class UsersPage {
  private readonly port = inject(USER_ADMINISTRATION_PORT);
  private readonly session = inject(SessionFacade);
  private readonly clipboard = inject(Clipboard);
  private readonly transloco = inject(TranslocoService);
  private readonly injector = inject(Injector);
  private readonly outcome = viewChild<ElementRef<HTMLElement>>('outcome');
  readonly filters = FILTERS;
  protected readonly firstAccessOptions: readonly FirstAccess[] = ['link', 'password'];
  readonly page = signal<Page<UserSummary>>({
    items: [],
    page: 1,
    pageSize: 20,
    totalItems: 0,
    totalPages: 0,
  });
  readonly roles = signal<readonly string[]>([]);
  readonly counts = signal<FilterCounts>({});
  readonly loading = signal(true);
  readonly error = signal<ApplicationError | undefined>(undefined);
  readonly query = signal('');
  readonly status = signal('');
  readonly role = signal('');
  private readonly applied = signal('');
  private request = 0;

  readonly drawerOpen = signal(false);
  readonly selected = signal<UserDetail | undefined>(undefined);
  readonly busy = signal(false);
  readonly drawerError = signal<ApplicationError | undefined>(undefined);
  readonly saved = signal<
    'profile' | 'roles' | 'unblocked' | 'blocked' | 'link' | 'twoStep' | undefined
  >(undefined);
  /** Only in memory, and only until the drawer closes or shows another person. */
  readonly temporaryPassword = signal<string | undefined>(undefined);
  readonly firstAccess = signal<FirstAccess>('link');
  readonly copied = signal(false);
  readonly pending = signal<AccessAction | undefined>(undefined);
  readonly chosenRoles = signal<ReadonlySet<string>>(new Set());
  readonly model = signal({ userName: '', displayName: '', email: '' });
  readonly userForm = form(this.model, (path) => {
    required(path.userName);
    minLength(path.userName, USER_NAME_LENGTH.min);
    maxLength(path.userName, USER_NAME_LENGTH.max);
    required(path.displayName);
    maxLength(path.displayName, 200);
    required(path.email, { when: () => !this.selected() && this.firstAccess() === 'link' });
    email(path.email);
    maxLength(path.email, 256);
  });

  /** USR-004: the API refuses changes to the administrator's own access, so they are not offered. */
  protected readonly isSelf = computed(() => {
    const user = this.selected();
    return !!user && user.id.toLowerCase() === this.session.user()?.id.toLowerCase();
  });
  /** Roles the person holds stay visible even when the role list could not be read. */
  protected readonly offeredRoles = computed(() => [
    ...new Set([...this.roles(), ...(this.selected()?.roles ?? [])]),
  ]);
  protected readonly rolesChanged = computed(() => {
    const held = this.selected()?.roles ?? [];
    const chosen = this.chosenRoles();
    return held.length !== chosen.size || held.some((role) => !chosen.has(role));
  });
  protected readonly confirmation = computed<ActionConfirmationRequest | undefined>(() => {
    const action = this.pending();
    const user = this.selected();
    if (!action || !user) return undefined;
    const translate = (key: string) =>
      this.transloco.translate<string>(`users.confirm.${action}.${key}`, {
        name: user.displayName,
      });
    return {
      title: translate('title'),
      description: translate('description'),
      actionLabel: translate('action'),
      requireReason: action === 'block' || action === 'twoStep',
    };
  });

  constructor() {
    void this.load();
    void this.loadRoles();
  }

  /** The label of a seeded role; a role created later is shown by its own name. */
  protected roleLabel(role: string) {
    return this.optional(`roles.${role}`) ?? role;
  }
  protected roleHelp(role: string) {
    return this.optional(`users.roleHelp.${role}`) ?? '';
  }
  protected roleSummary(user: UserSummary) {
    return user.roles.map((role) => this.roleLabel(role)).join(', ') || '—';
  }

  async load() {
    await Promise.all([this.loadPage(), this.loadCounts()]);
  }

  search() {
    this.applied.set(this.query().trim());
    this.firstPage();
    void this.load();
  }
  filter(status: string) {
    this.status.set(status);
    this.firstPage();
    void this.loadPage();
  }
  filterRole(role: string) {
    this.role.set(role);
    this.firstPage();
    void this.load();
  }
  move(delta: number) {
    this.page.update((value) => ({ ...value, page: value.page + delta }));
    void this.loadPage();
  }

  startCreate() {
    this.show(undefined);
    this.model.set({ userName: '', displayName: '', email: '' });
    this.firstAccess.set('link');
    this.drawerOpen.set(true);
    this.retryRoles();
  }
  async open(id: string) {
    const result = await this.port.get(id);
    if (!result.ok) {
      (this.drawerOpen() ? this.drawerError : this.error).set(result.error);
      return;
    }
    this.show(result.value);
    this.drawerOpen.set(true);
    this.retryRoles();
  }
  reopen() {
    const user = this.selected();
    if (user) void this.open(user.id);
  }
  close() {
    this.drawerOpen.set(false);
    this.show(undefined);
  }
  toggleRole(role: string, chosen: boolean) {
    this.chosenRoles.update((roles) => {
      const next = new Set(roles);
      if (chosen) next.add(role);
      else next.delete(role);
      return next;
    });
  }

  async save(event: Event) {
    event.preventDefault();
    if (this.userForm().invalid() || this.busy()) return;
    const { userName, displayName, email } = this.model();
    const profile = { displayName: displayName.trim(), email: email.trim() };
    const user = this.selected();
    if (user) {
      const roles = this.chosenRoles();
      if (await this.apply(() => this.port.updateProfile(user, profile))) {
        this.chosenRoles.set(roles); // a pending role choice survives saving the name
        this.saved.set('profile');
      }
      return;
    }
    const temporaryPassword =
      this.firstAccess() === 'password' ? createTemporaryPassword(randomBelow) : undefined;
    const created = await this.apply(() =>
      this.port.create({
        ...profile,
        userName: userName.trim(),
        temporaryPassword,
        roles: [...this.chosenRoles()],
      }),
    );
    if (!created) return;
    if (temporaryPassword) this.temporaryPassword.set(temporaryPassword);
    else this.saved.set('link');
  }

  async saveRoles(user: UserDetail) {
    const typed = this.model();
    if (await this.apply(() => this.port.changeRoles(user, [...this.chosenRoles()]))) {
      this.model.set(typed);
      this.saved.set('roles');
    }
  }

  async confirm(reason: string) {
    const user = this.selected();
    const action = this.pending();
    this.pending.set(undefined);
    if (!user || !action) return;
    if (action === 'reset') {
      const temporaryPassword = createTemporaryPassword(randomBelow);
      if (await this.apply(() => this.port.resetPassword(user, temporaryPassword)))
        this.temporaryPassword.set(temporaryPassword);
    } else if (action === 'link') {
      if (await this.apply(() => this.port.sendAccessLink(user))) this.saved.set('link');
    } else if (action === 'twoStep') {
      if (await this.apply(() => this.port.removeTwoStep(user, reason))) this.saved.set('twoStep');
    } else if (await this.apply(() => this.port.changeActive(user, action === 'unblock', reason)))
      this.saved.set(action === 'unblock' ? 'unblocked' : 'blocked');
  }

  copyPassword(password: string) {
    this.copied.set(this.clipboard.copy(password));
  }

  /** Runs one change; on success the drawer shows the stored user and the list is read again. */
  private async apply(change: () => Promise<Result<UserDetail>>) {
    if (this.busy()) return false;
    this.busy.set(true);
    this.saved.set(undefined);
    const result = await change();
    this.busy.set(false);
    this.revealOutcome();
    if (!result.ok) {
      this.drawerError.set(result.error);
      return false;
    }
    this.show(result.value);
    void this.load();
    return true;
  }

  /** The buttons are below the fold of a long drawer; the answer (above all the one-time password) is at its top. */
  private revealOutcome() {
    afterNextRender(() => this.outcome()?.nativeElement.scrollIntoView({ block: 'start' }), {
      injector: this.injector,
    });
  }

  private show(user: UserDetail | undefined) {
    // Saving something else about the same person must not take away a password that was not copied yet.
    if (user?.id !== this.selected()?.id) this.temporaryPassword.set(undefined);
    this.selected.set(user);
    this.drawerError.set(undefined);
    this.saved.set(undefined);
    this.copied.set(false);
    this.chosenRoles.set(new Set(user?.roles ?? []));
    if (user)
      this.model.set({
        userName: user.userName,
        displayName: user.displayName,
        email: user.email,
      });
  }

  private firstPage() {
    this.page.update((value) => ({ ...value, page: 1 }));
  }

  private async loadPage() {
    const request = ++this.request;
    this.loading.set(true);
    const result = await this.port.list({
      page: this.page().page,
      pageSize: 20,
      q: this.applied(),
      active: activeFlag(this.status()),
      role: this.role(),
    });
    if (request !== this.request) return; // a newer search or filter owns the list
    this.loading.set(false);
    if (result.ok) {
      this.page.set(result.value);
      this.error.set(undefined);
    } else this.error.set(result.error);
  }

  private async loadCounts() {
    const q = this.applied();
    const role = this.role();
    const counts = await countByFilter(FILTERS, (status) =>
      this.port.list({ page: 1, pageSize: 1, q, role, active: activeFlag(status) }),
    );
    if (q === this.applied() && role === this.role()) this.counts.set(counts);
  }

  private async loadRoles() {
    const result = await this.port.roles();
    if (result.ok) this.roles.set(result.value);
    else (this.drawerOpen() ? this.drawerError : this.error).set(result.error);
  }

  private retryRoles() {
    if (this.roles().length === 0) void this.loadRoles();
  }

  private optional(key: string): string | undefined {
    const value = this.transloco.translate<string>(key);
    return value && value !== key ? value : undefined;
  }
}
