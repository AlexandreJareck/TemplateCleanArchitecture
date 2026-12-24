import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { success, type Result } from '@application/common/result';
import type { FileOwner, StoredFile } from '@application/files/files';
import { FILE_PORT } from '../state/ports';
import {
  action,
  click,
  deferred,
  find,
  problem,
  provideTestSession,
  provideTestTransloco,
  settle,
  text,
} from '../testing/presentation-test-kit';
import { Attachments, type AttachmentItem } from './attachments';

@Component({
  imports: [Attachments],
  template: `
    @if (open()) {
      <app-attachments
        [items]="items()"
        [owner]="owner"
        [attach]="attach"
        [canAdd]="canAdd()"
        [canRemove]="true"
        [draft]="draft()"
        [(busy)]="busy"
        (removed)="removed.push($event.id)"
      />
    }
  `,
})
class Host {
  readonly open = signal(true);
  readonly items = signal<readonly AttachmentItem[]>([]);
  readonly canAdd = signal(true);
  readonly draft = signal(false);
  readonly busy = signal(false);
  readonly owner: FileOwner = { type: 'purchase-requisition', id: 'r1' };
  readonly removed: string[] = [];
  accept = true;
  readonly attach = (file: StoredFile) => {
    if (this.accept) this.items.update((items) => [...items, { ...file, fileId: file.id }]);
    return this.accept;
  };
}

const item = (id: string, extra: Partial<AttachmentItem> = {}): AttachmentItem => ({
  id,
  fileId: `file-${id}`,
  fileName: `${id}.pdf`,
  mediaType: 'application/pdf',
  length: 2048,
  ...extra,
});

async function setup(permissions = ['files.upload']) {
  const port = {
    upload: vi.fn(async (file: { name: string; size: number }): Promise<Result<StoredFile>> =>
      success({ id: file.name, fileName: file.name, mediaType: 'x', length: file.size }),
    ),
    download: vi.fn(async (): Promise<Result<void>> => success(undefined)),
  };
  TestBed.configureTestingModule({
    imports: [Host],
    providers: [
      ...provideTestTransloco(),
      ...provideTestSession(permissions),
      { provide: FILE_PORT, useValue: port },
    ],
  });
  const fixture = TestBed.createComponent(Host);
  await settle(fixture);
  const root = fixture.nativeElement as HTMLElement;
  document.body.append(root); // so focus can be observed
  const pick = (...files: File[]) => {
    const input = find<HTMLInputElement>(root, 'input[type=file]');
    Object.defineProperty(input, 'files', { configurable: true, value: files });
    input.dispatchEvent(new Event('change'));
  };
  return { fixture, root, port, pick, host: fixture.componentInstance };
}

const file = (name: string, content = 'abc') => new File([content], name);

/** jsdom has no DragEvent; the component reads only `dataTransfer`. */
function drag(type: string, files: File[]) {
  const event = new Event(type, { bubbles: true, cancelable: true });
  Object.defineProperty(event, 'dataTransfer', { value: { files, types: ['Files'] } });
  return event;
}

describe('Attachments (D34)', () => {
  it('sends the chosen files one by one and lists each one once it is attached', async () => {
    const { fixture, root, port, pick, host } = await setup();
    const first = deferred<Result<StoredFile>>();
    port.upload.mockReturnValueOnce(first.promise);
    pick(file('a.pdf'), file('b.csv'));
    await settle(fixture);
    expect(port.upload).toHaveBeenCalledTimes(1);
    expect(port.upload.mock.calls[0]![0].name).toBe('a.pdf');
    expect(host.busy()).toBe(true);
    expect(text(find(root, '[role=status]'))).toContain('a.pdf');
    first.resolve(success({ id: 'a', fileName: 'a.pdf', mediaType: '', length: 3 }));
    await settle(fixture);
    expect(port.upload).toHaveBeenCalledTimes(2);
    expect(port.upload).toHaveBeenLastCalledWith(
      expect.objectContaining({ name: 'b.csv' }),
      host.owner,
      expect.any(AbortSignal),
    );
    expect(host.busy()).toBe(false);
    expect([...root.querySelectorAll('.files strong')].map(text)).toEqual(['a.pdf', 'b.csv']);
  });

  it('refuses a wrong type, an empty file and what exceeds the limit without uploading them', async () => {
    const { fixture, root, port, pick, host } = await setup();
    host.items.set(Array.from({ length: 9 }, (_, index) => item(`f${index}`)));
    await settle(fixture);
    pick(file('x.exe'), file('vazio.pdf', ''), file('ok.pdf'), file('sobra.pdf'));
    await settle(fixture);
    expect(port.upload).toHaveBeenCalledTimes(1);
    const refused = [...root.querySelectorAll('.refused li')].map(text);
    expect(refused).toEqual([
      'x.exe: attachments.refused.typeNotAllowed',
      'vazio.pdf: attachments.refused.empty',
      'sobra.pdf: attachments.refused.tooMany',
    ]);
    expect(root.querySelector('.drop')).toBeNull();
    expect(text(root)).toContain('attachments.full');
  });

  it('stops at the first failure and says which files were not sent', async () => {
    const { fixture, root, port, pick } = await setup();
    port.upload.mockResolvedValueOnce(problem('unavailable', 'file.unavailable'));
    pick(file('a.pdf'), file('b.pdf'));
    await settle(fixture);
    expect(port.upload).toHaveBeenCalledTimes(1);
    expect(text(find(root, '.failed-name'))).toBe('a.pdf');
    expect(text(find(root, '[data-testid=problem-feedback]'))).toContain('file.unavailable');
    expect(text(find(root, '.refused'))).toContain('b.pdf: attachments.refused.notSent');
    pick(file('b.pdf'));
    await settle(fixture);
    expect(root.querySelector('.failed-name')).toBeNull();
    expect(root.querySelector('.refused')).toBeNull();
  });

  it('points to the page when the uploaded file could not be linked to the record', async () => {
    const { fixture, root, pick, host } = await setup();
    host.accept = false;
    pick(file('a.pdf'));
    await settle(fixture);
    expect(text(find(root, '.refused'))).toBe('a.pdf: attachments.refused.notLinked');
    expect(host.busy()).toBe(false);
  });

  it('takes dropped files and never lets a stray drop replace the page', async () => {
    const { fixture, root, port, host } = await setup();
    const area = find(root, '.drop');
    area.dispatchEvent(drag('dragover', []));
    await settle(fixture);
    expect(area.classList).toContain('over');
    area.dispatchEvent(drag('dragleave', []));
    area.dispatchEvent(drag('drop', [file('a.pdf')]));
    await settle(fixture);
    expect(area.classList).not.toContain('over');
    expect(port.upload).toHaveBeenCalledTimes(1);
    const stray = drag('drop', [file('b.pdf')]);
    window.dispatchEvent(stray);
    expect(stray.defaultPrevented).toBe(true);
    expect(port.upload).toHaveBeenCalledTimes(1);
    host.canAdd.set(false);
    await settle(fixture);
    const ignored = drag('drop', [file('b.pdf')]);
    window.dispatchEvent(ignored);
    expect(ignored.defaultPrevented).toBe(false);
  });

  it('downloads attached files and only describes the old ones that have no file', async () => {
    const { fixture, root, port, host } = await setup([]);
    host.items.set([item('a'), item('velho', { fileId: undefined })]);
    await settle(fixture);
    const downloads = root.querySelectorAll('button[aria-label^="attachments.download"]');
    expect(downloads).toHaveLength(1);
    expect(text(root)).toContain('attachments.detailsOnly');
    port.download.mockResolvedValueOnce(problem('not-found', 'not-found'));
    click(root, 'attachments.download');
    await settle(fixture);
    expect(port.download).toHaveBeenCalledWith('file-a', 'a.pdf', expect.any(AbortSignal));
    expect(text(find(root, '.failed-name'))).toBe('a.pdf');
    click(root, 'attachments.download');
    await settle(fixture);
    expect(root.querySelector('.failed-name')).toBeNull();
  });

  it('removes only files that are not part of a submitted revision', async () => {
    const { fixture, root, host } = await setup();
    host.items.set([item('novo'), item('enviado', { locked: true })]);
    await settle(fixture);
    const removes = root.querySelectorAll<HTMLElement>('button[aria-label^="attachments.remove"]');
    expect(removes).toHaveLength(1);
    removes[0]!.click();
    expect(host.removed).toEqual(['novo']);
    expect(document.activeElement).toBe(find(root, '.drop button'));
    host.items.set(Array.from({ length: 10 }, (_, index) => item(`f${index}`)));
    await settle(fixture);
    find(root, '[aria-label="attachments.remove: f0.pdf"]').click();
    expect(document.activeElement).toBe(find(root, 'app-attachments'));
  });

  it('offers no download before the record is saved and no upload without the permission', async () => {
    const { fixture, root, host } = await setup([]);
    expect(text(root)).toContain('attachments.none');
    expect(root.querySelector('.drop')).toBeNull();
    host.draft.set(true);
    host.items.set([item('a')]);
    await settle(fixture);
    expect(action(root, 'attachments.download')).toBeUndefined();
    expect(text(root)).toContain('attachments.onSave');
  });

  it('cancels the upload and attaches nothing when the screen closes', async () => {
    const { fixture, port, pick, host } = await setup();
    const upload = deferred<Result<StoredFile>>();
    port.upload.mockReturnValueOnce(upload.promise);
    pick(file('a.pdf'), file('b.pdf'));
    await settle(fixture);
    host.open.set(false);
    await settle(fixture);
    expect((port.upload.mock.calls[0] as unknown[])[2]).toMatchObject({ aborted: true });
    upload.resolve(success({ id: 'a', fileName: 'a.pdf', mediaType: '', length: 3 }));
    await settle(fixture);
    expect(host.items()).toEqual([]);
    expect(port.upload).toHaveBeenCalledTimes(1);
  });
});
