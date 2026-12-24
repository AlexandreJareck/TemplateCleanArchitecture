import { describe, expect, it } from 'vitest';
import { FILE_LIMITS, FileUseCases } from './files';

describe('FileUseCases (FIL-002)', () => {
  it('takes the media type from the extension, whatever its case', () => {
    expect(FileUseCases.mediaType('Proposta.PDF')).toBe('application/pdf');
    expect(FileUseCases.mediaType('itens.v2.csv')).toBe('text/csv');
    expect(FileUseCases.mediaType('foto.jpg')).toBe(FileUseCases.mediaType('foto.jpeg'));
    expect(FileUseCases.mediaType('macro.xlsm')).toBeUndefined();
    expect(FileUseCases.mediaType('.pdf')).toBeUndefined();
    expect(FileUseCases.mediaType('a.constructor')).toBeUndefined();
  });

  it('explains why a file cannot be sent before uploading it', () => {
    expect(FileUseCases.problem({ name: 'a.pdf', size: FILE_LIMITS.maxBytes })).toBeUndefined();
    expect(FileUseCases.problem({ name: 'a.pdf', size: FILE_LIMITS.maxBytes + 1 })).toBe(
      'tooLarge',
    );
    expect(FileUseCases.problem({ name: 'a.pdf', size: 0 })).toBe('empty');
    expect(FileUseCases.problem({ name: 'a.exe', size: 10 })).toBe('typeNotAllowed');
  });

  it('offers the same extensions to the file picker', () => {
    expect(FileUseCases.accept).toBe('.pdf,.png,.jpg,.jpeg,.txt,.csv,.xlsx,.docx');
  });
});
