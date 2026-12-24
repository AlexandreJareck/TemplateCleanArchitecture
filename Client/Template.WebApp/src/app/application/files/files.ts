import type { Result } from '../common/result';

/** Records that accept files (D34): quotes belong to their request for quotation, receipts to their order. */
export type FileOwnerType = 'purchase-requisition' | 'request-for-quotation' | 'purchase-order';

export interface FileOwner {
  readonly type: FileOwnerType;
  readonly id: string;
}

/** A file chosen on the user's device; the browser `File` satisfies it and only the adapter reads its bytes. */
export interface LocalFile {
  readonly name: string;
  readonly size: number;
}

/** An uploaded file that no record uses yet; the server discards it if it is never attached. */
export interface StoredFile {
  readonly id: string;
  readonly fileName: string;
  readonly mediaType: string;
  readonly length: number;
}

/** An attachment of a saved record. Older ones have only their description, so no `fileId` and nothing to download. */
export interface Attachment {
  readonly id: string;
  readonly fileId?: string;
  readonly fileName: string;
  readonly mediaType: string;
  readonly length: number;
}

export interface FilePort {
  upload(file: LocalFile, owner: FileOwner, signal?: AbortSignal): Promise<Result<StoredFile>>;
  /** Streams the content through the API and hands it to the browser as a download. */
  download(fileId: string, fileName: string, signal?: AbortSignal): Promise<Result<void>>;
}

/** FIL-002 limits, checked here only to answer before the upload; the server decides again. */
export const FILE_LIMITS = { maxBytes: 10 * 1024 * 1024, maxPerRecord: 10 } as const;

const MEDIA_TYPES: ReadonlyMap<string, string> = new Map([
  ['pdf', 'application/pdf'],
  ['png', 'image/png'],
  ['jpg', 'image/jpeg'],
  ['jpeg', 'image/jpeg'],
  ['txt', 'text/plain'],
  ['csv', 'text/csv'],
  ['xlsx', 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet'],
  ['docx', 'application/vnd.openxmlformats-officedocument.wordprocessingml.document'],
]);

export type FileProblem = 'empty' | 'tooLarge' | 'typeNotAllowed';

export class FileUseCases {
  /** Value of the file picker's `accept`. */
  static readonly accept = [...MEDIA_TYPES.keys()].map((extension) => `.${extension}`).join(',');

  /** Taken from the extension: browsers report no type, or another one, for some allowed files such as CSV. */
  static mediaType(fileName: string): string | undefined {
    const dot = fileName.lastIndexOf('.');
    return dot > 0 ? MEDIA_TYPES.get(fileName.slice(dot + 1).toLowerCase()) : undefined;
  }

  static problem(file: LocalFile): FileProblem | undefined {
    if (!FileUseCases.mediaType(file.name)) return 'typeNotAllowed';
    if (file.size === 0) return 'empty';
    return file.size > FILE_LIMITS.maxBytes ? 'tooLarge' : undefined;
  }
}
