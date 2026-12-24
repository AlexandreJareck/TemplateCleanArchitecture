import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  ElementRef,
  inject,
  input,
  model,
  output,
  signal,
  viewChild,
} from '@angular/core';
import type { ApplicationError } from '@application/common/application-error';
import {
  FILE_LIMITS,
  FileUseCases,
  type Attachment,
  type FileOwner,
  type FileProblem,
  type LocalFile,
  type StoredFile,
} from '@application/files/files';
import { TranslocoPipe } from '@jsverse/transloco';
import { NgIcon, provideIcons } from '@ng-icons/core';
import { lucideLoaderCircle, lucideUpload } from '@ng-icons/lucide';
import { HlmButton } from '@presentation/shared-ui/button';
import { FILE_PORT } from '../state/ports';
import { SessionFacade } from '../state/session.facade';
import { FileSizePipe } from './display';
import { ProblemFeedback } from './procurement-ui';

/** An attachment on screen; a locked one belongs to a submitted revision and cannot be removed. */
export type AttachmentItem = Attachment & { readonly locked?: boolean };

/** Links an uploaded file to the record; `false` means the page is showing why it could not. */
export type AttachFile = (file: StoredFile) => boolean | Promise<boolean>;

type Refusal = FileProblem | 'tooMany' | 'notLinked' | 'notSent';

const KINDS: Readonly<Record<string, string>> = {
  PDF: 'document',
  PNG: 'image',
  JPG: 'image',
  JPEG: 'image',
  XLSX: 'sheet',
  CSV: 'sheet',
};

/**
 * Attachments of a requisition, quote or receipt (D34): list with download, and picking or dropping new files. Files
 * are sent one by one because every link to a saved record needs the version the previous one returned. With `draft`
 * the record is not saved yet, so its files are only linked, and can only be downloaded, after the page saves it.
 */
@Component({
  selector: 'app-attachments',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe, NgIcon, HlmButton, FileSizePipe, ProblemFeedback],
  providers: [provideIcons({ lucideLoaderCircle, lucideUpload })],
  // A file dropped beside the area would open in the tab and lose what was typed.
  host: {
    tabindex: '-1',
    '(window:dragover)': 'keepPage($event)',
    '(window:drop)': 'keepPage($event)',
  },
  templateUrl: './attachments.html',
  styleUrl: './attachments.css',
})
export class Attachments {
  private readonly files = inject(FILE_PORT);
  private readonly session = inject(SessionFacade);
  private readonly leaving = new AbortController();
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  private readonly picker = viewChild<ElementRef<HTMLButtonElement>>('picker');

  readonly items = input.required<readonly AttachmentItem[]>();
  readonly owner = input<FileOwner>();
  readonly attach = input<AttachFile>();
  readonly canAdd = input(false);
  readonly canRemove = input(false);
  readonly draft = input(false);
  readonly removed = output<AttachmentItem>();
  readonly reload = output<void>();
  /** Two-way, so a form can wait for the upload before saving; a page that hides the component resets it. */
  readonly busy = model(false);

  protected readonly accept = FileUseCases.accept;
  protected readonly limits = {
    size: FILE_LIMITS.maxBytes / (1024 * 1024),
    count: FILE_LIMITS.maxPerRecord,
  };
  protected readonly uploading = signal<string | undefined>(undefined);
  protected readonly over = signal(false);
  protected readonly refused = signal<readonly { name: string; reason: Refusal }[]>([]);
  protected readonly failed = signal<{ name: string; error: ApplicationError } | undefined>(
    undefined,
  );
  protected readonly mayAdd = computed(
    () => this.canAdd() && !!this.owner() && this.session.can('files.upload'),
  );
  protected readonly full = computed(() => this.items().length >= FILE_LIMITS.maxPerRecord);

  constructor() {
    inject(DestroyRef).onDestroy(() => this.leaving.abort());
  }

  protected extension(item: AttachmentItem) {
    return item.fileName.slice(item.fileName.lastIndexOf('.') + 1).toUpperCase();
  }

  protected kind(item: AttachmentItem) {
    return KINDS[this.extension(item)] ?? 'text';
  }

  protected choose(input: HTMLInputElement) {
    if (!this.busy()) input.click();
  }

  protected picked(input: HTMLInputElement) {
    const files = [...(input.files ?? [])];
    input.value = ''; // so the same file can be chosen again after a problem
    void this.add(files);
  }

  protected dropped(event: DragEvent) {
    event.preventDefault();
    this.over.set(false);
    void this.add([...(event.dataTransfer?.files ?? [])]);
  }

  protected keepPage(event: DragEvent) {
    if (this.mayAdd() && event.dataTransfer?.types.includes('Files')) event.preventDefault();
  }

  protected remove(item: AttachmentItem) {
    this.removed.emit(item);
    (this.picker()?.nativeElement ?? this.host).focus(); // the pressed button is leaving the page
  }

  protected async download(item: AttachmentItem) {
    if (!item.fileId) return;
    this.failed.set(undefined);
    const result = await this.files.download(item.fileId, item.fileName, this.leaving.signal);
    if (!result.ok) this.failed.set({ name: item.fileName, error: result.error });
  }

  async add(files: readonly LocalFile[]) {
    const owner = this.owner();
    if (!this.mayAdd() || !owner || this.busy() || files.length === 0) return;
    this.failed.set(undefined);
    const free = FILE_LIMITS.maxPerRecord - this.items().length;
    const refused: { name: string; reason: Refusal }[] = [];
    const accepted: LocalFile[] = [];
    for (const file of files) {
      const reason =
        FileUseCases.problem(file) ?? (accepted.length >= free ? ('tooMany' as const) : undefined);
      if (reason) refused.push({ name: file.name, reason });
      else accepted.push(file);
    }
    this.refused.set(refused);
    this.busy.set(true);
    for (const [index, file] of accepted.entries()) {
      this.uploading.set(file.name);
      const sent = await this.send(file, owner);
      if (this.leaving.signal.aborted) return;
      if (sent) continue;
      const waiting = accepted.slice(index + 1);
      this.refused.update((list) => [
        ...list,
        ...waiting.map(({ name }) => ({ name, reason: 'notSent' as const })),
      ]);
      break;
    }
    this.uploading.set(undefined);
    this.busy.set(false);
  }

  private async send(file: LocalFile, owner: FileOwner) {
    const result = await this.files.upload(file, owner, this.leaving.signal);
    if (this.leaving.signal.aborted) return false;
    if (result.ok) {
      if (await this.attach()?.(result.value)) return true;
      this.refused.update((list) => [...list, { name: file.name, reason: 'notLinked' }]);
      return false;
    }
    this.failed.set({ name: file.name, error: result.error });
    return false;
  }
}
