import { inject, Injectable } from '@angular/core';
import type { ApplicationError } from '@application/common/application-error';
import { failure, success, type Result } from '@application/common/result';
import {
  FileUseCases,
  type Attachment,
  type FileOwner,
  type FilePort,
  type LocalFile,
  type StoredFile,
} from '@application/files/files';
import { firstValueFrom, fromEvent, takeUntil, type Observable } from 'rxjs';
import { FilesService } from '../generated/files/files.service';
import { mapProblem, withJsonProblem } from '../../http/problem-mapper';
import { BrowserFileSaver } from '../../runtime/browser-file-saver';

/**
 * Generated-client adapter of the attachment contract (D34): the bytes travel once as `multipart/form-data` with the
 * media type of the extension, and a download is a Blob fetched with the bearer token; no storage URL is involved.
 */
@Injectable({ providedIn: 'root' })
export class FileApiAdapter implements FilePort {
  private readonly files = inject(FilesService);
  private readonly saver = inject(BrowserFileSaver);

  async upload(
    file: LocalFile,
    owner: FileOwner,
    signal?: AbortSignal,
  ): Promise<Result<StoredFile>> {
    if (!(file instanceof Blob)) return failure({ kind: 'unexpected', code: 'unexpected' });
    const content = new File([file], file.name, { type: FileUseCases.mediaType(file.name) });
    try {
      const stored = await first(
        this.files.postApiV2Files({ file: content, ownerType: owner.type, ownerId: owner.id }),
        signal,
      );
      return success({
        id: stored.id ?? '',
        fileName: stored.fileName ?? file.name,
        mediaType: stored.mediaType ?? '',
        length: stored.length ?? file.size,
      });
    } catch (error) {
      return failure(uploadProblem(mapProblem(error, signal)));
    }
  }

  async download(fileId: string, fileName: string, signal?: AbortSignal): Promise<Result<void>> {
    try {
      this.saver.save(await first(this.files.getApiV2FilesIdContent(fileId), signal), fileName);
      return success(undefined);
    } catch (error) {
      return failure(mapProblem(await withJsonProblem(error), signal));
    }
  }
}

/** Optional API fields of the three attachment views, which share this shape. */
interface AttachmentView {
  id?: string;
  fileId?: string | null;
  fileName?: string | null;
  mediaType?: string | null;
  length?: number;
}

export function mapAttachment(value: AttachmentView): Attachment {
  return {
    id: value.id ?? '',
    fileId: value.fileId ?? undefined,
    fileName: value.fileName ?? '',
    mediaType: value.mediaType ?? '',
    length: value.length ?? 0,
  };
}

/** The reverse proxy refuses a very large body by itself, without the API's problem code. */
function uploadProblem(error: ApplicationError): ApplicationError {
  return error.code === 'http.413' ? { ...error, code: 'file.too-large' } : error;
}

function first<T>(source: Observable<T>, signal: AbortSignal | undefined) {
  return firstValueFrom(signal ? source.pipe(takeUntil(fromEvent(signal, 'abort'))) : source);
}
