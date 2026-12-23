import { DOCUMENT } from '@angular/common';
import { TestBed } from '@angular/core/testing';
import { BrowserFileSaver } from './browser-file-saver';

describe('BrowserFileSaver', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('clicks a temporary link with the server file name and revokes the object URL', () => {
    vi.useFakeTimers();
    const revoke = vi.fn();
    const create = vi.fn(() => 'blob:synthetic');
    Object.assign(URL, { createObjectURL: create, revokeObjectURL: revoke });
    let clicked: { href: string; download: string; attached: boolean } | undefined;
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (
      this: HTMLAnchorElement,
    ) {
      clicked = { href: this.href, download: this.download, attached: this.isConnected };
    });
    const content = new Blob(['x']);

    TestBed.inject(BrowserFileSaver).save(content, 'pedido.pdf');

    expect(create).toHaveBeenCalledWith(content);
    expect(clicked).toEqual({ href: 'blob:synthetic', download: 'pedido.pdf', attached: true });
    expect(document.querySelector('a[download]')).toBeNull();
    expect(revoke).not.toHaveBeenCalled();
    vi.runAllTimers();
    expect(revoke).toHaveBeenCalledWith('blob:synthetic');
  });

  it('does nothing without a window', () => {
    const saver = TestBed.runInInjectionContext(() => new BrowserFileSaver());
    Object.assign(saver, { document: { defaultView: null } satisfies Partial<Document> });
    expect(() => saver.save(new Blob([]), 'x.pdf')).not.toThrow();
    expect(TestBed.inject(DOCUMENT)).toBe(document);
  });
});
