import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError, type Observable } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { FilesService } from '../generated/files/files.service';
import { BrowserFileSaver } from '../../runtime/browser-file-saver';
import { FileApiAdapter, mapAttachment } from './file-api-adapter';

const owner = { type: 'purchase-order', id: 'po-1' } as const;

function adapter(service: object, save = vi.fn()) {
  TestBed.configureTestingModule({
    providers: [
      { provide: FilesService, useValue: service },
      { provide: BrowserFileSaver, useValue: { save } },
    ],
  });
  return TestBed.inject(FileApiAdapter);
}

const rejected = (status: number, error?: unknown) => ({
  postApiV2Files: () => throwError(() => new HttpErrorResponse({ status, error })),
});

describe('FileApiAdapter (D34)', () => {
  it('sends the bytes with the media type of the extension, not the one of the browser', async () => {
    const post = vi.fn<(body: { file: File }) => Observable<object>>(() =>
      of({ id: 'f1', fileName: 'itens.csv', mediaType: 'text/csv', length: 3 }),
    );
    const file = new File(['a;b'], 'itens.csv', { type: 'application/vnd.ms-excel' });
    const result = await adapter({ postApiV2Files: post }).upload(file, owner);
    expect(result).toEqual({
      ok: true,
      value: { id: 'f1', fileName: 'itens.csv', mediaType: 'text/csv', length: 3 },
    });
    const body = post.mock.calls[0]![0];
    expect(body).toMatchObject({ ownerType: 'purchase-order', ownerId: 'po-1' });
    expect(body.file.type).toBe('text/csv');
    expect(body.file.size).toBe(3);
  });

  it('explains a refusal of the API and of the reverse proxy with the same codes', async () => {
    const file = new File(['x'], 'a.pdf');
    expect(await adapter(rejected(413, '<html></html>')).upload(file, owner)).toMatchObject({
      ok: false,
      error: { kind: 'business-rule', code: 'file.too-large' },
    });
    TestBed.resetTestingModule();
    expect(
      await adapter(rejected(415, { code: 'file.type-not-allowed' })).upload(file, owner),
    ).toMatchObject({ error: { kind: 'business-rule', code: 'file.type-not-allowed' } });
  });

  it('refuses something that is not a browser file', async () => {
    const result = await adapter({}).upload({ name: 'a.pdf', size: 1 }, owner);
    expect(result).toMatchObject({ ok: false, error: { kind: 'unexpected' } });
  });

  it('saves the downloaded content and reads the problem of a failed download', async () => {
    const save = vi.fn();
    const content = new Blob(['abc']);
    const subject = adapter({ getApiV2FilesIdContent: () => of(content) }, save);
    expect(await subject.download('f1', 'nota.pdf', new AbortController().signal)).toMatchObject({
      ok: true,
    });
    expect(save).toHaveBeenCalledWith(content, 'nota.pdf');
    TestBed.resetTestingModule();
    const failing = adapter({
      getApiV2FilesIdContent: () =>
        throwError(
          () =>
            new HttpErrorResponse({
              status: 503,
              error: new Blob([JSON.stringify({ code: 'file.unavailable' })]),
            }),
        ),
    });
    expect(await failing.download('f1', 'nota.pdf')).toMatchObject({
      error: { kind: 'unavailable', code: 'file.unavailable' },
    });
  });

  it('keeps an old attachment without a file apart from a downloadable one', () => {
    expect(mapAttachment({ id: 'a1', fileId: null, fileName: 'a.pdf' }).fileId).toBeUndefined();
    expect(mapAttachment({ id: 'a2', fileId: 'f2' })).toMatchObject({ id: 'a2', fileId: 'f2' });
  });
});
