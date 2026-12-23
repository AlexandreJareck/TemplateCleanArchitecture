import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { provideTestTransloco, settle, text } from '../testing/presentation-test-kit';
import { StatusPage } from './status.page';

async function link(key: string, returnUrl?: string) {
  TestBed.configureTestingModule({
    imports: [StatusPage],
    providers: [
      ...provideTestTransloco('pt-BR'),
      provideRouter([]),
      {
        provide: ActivatedRoute,
        useValue: {
          snapshot: {
            data: { key },
            queryParamMap: convertToParamMap(returnUrl ? { returnUrl } : {}),
          },
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(StatusPage);
  await settle(fixture);
  const anchor = (fixture.nativeElement as HTMLElement).querySelector('a')!;
  return { label: text(anchor), href: anchor.getAttribute('href') };
}

describe('StatusPage', () => {
  it('returns to the page that could not be opened', async () => {
    expect(await link('status.busy', '/requisitions/7?tab=lines')).toEqual({
      label: 'Tentar novamente',
      href: '/requisitions/7?tab=lines',
    });
  });

  it.each(['https://example.test', '//example.test', '/\\example.test'])(
    'never leaves the application for %s',
    async (url) => {
      expect((await link('status.unavailable', url)).href).toBe('/');
    },
  );

  it('offers the home page when access is denied', async () => {
    expect(await link('status.forbidden')).toEqual({ label: 'Voltar ao início', href: '/' });
  });
});
