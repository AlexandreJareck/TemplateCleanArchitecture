import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom } from 'rxjs';
import { TranslocoHttpLoader } from './transloco-http-loader';

describe('TranslocoHttpLoader', () => {
  it('loads the catalog of the language and revalidates it after a deployment', async () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const http = TestBed.inject(HttpTestingController);
    const catalog = firstValueFrom(TestBed.inject(TranslocoHttpLoader).getTranslation('pt-BR'));
    const request = http.expectOne('/i18n/pt-BR.json');
    expect(request.request.headers.get('Cache-Control')).toBe('no-cache');
    request.flush({ hello: 'Olá' });
    expect(await catalog).toEqual({ hello: 'Olá' });
    http.verify();
  });
});
