import { signal, type EnvironmentProviders, type Provider } from '@angular/core';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import type { ApplicationError } from '@application/common/application-error';
import { failure, success } from '@application/common/result';
import type { FilePort } from '@application/files/files';
import type { Page } from '@application/master-data/master-data';
import type { CurrentUser } from '@application/session/session';
import { provideTransloco, type Translation, type TranslocoLoader } from '@jsverse/transloco';
import { of } from 'rxjs';
import ptBr from '../../../../public/i18n/pt-BR.json';
import { FILE_PORT, ORGANIZATION_SETTINGS_PORT, USER_DIRECTORY_PORT } from '../state/ports';
import { SessionFacade } from '../state/session.facade';

/**
 * Test-only helpers for presentation component specs: translations (key echo, or the real pt-BR catalog when the
 * visible copy is under test), route data, a fake session with chosen permissions and controllable promises.
 */
class KeyTranslationLoader implements TranslocoLoader {
  getTranslation() {
    return of<Translation>({});
  }
}

class PortugueseTranslationLoader implements TranslocoLoader {
  getTranslation() {
    return of<Translation>(ptBr as Translation);
  }
}

export function provideTestTransloco(
  catalog: 'keys' | 'pt-BR' = 'keys',
): (Provider | EnvironmentProviders)[] {
  return [
    provideTransloco({
      config: {
        availableLangs: ['pt-BR'],
        defaultLang: 'pt-BR',
        missingHandler: { logMissingKey: false },
      },
      loader: catalog === 'pt-BR' ? PortugueseTranslationLoader : KeyTranslationLoader,
    }),
  ];
}

export function provideTestRoute(
  params: Record<string, string> = {},
  data: Record<string, unknown> = {},
  query: Record<string, string> = {},
): (Provider | EnvironmentProviders)[] {
  return [
    provideRouter([]),
    {
      provide: ActivatedRoute,
      useValue: {
        paramMap: of(convertToParamMap(params)),
        snapshot: {
          paramMap: convertToParamMap(params),
          queryParamMap: convertToParamMap(query),
          data,
        },
      },
    },
  ];
}

/** A signed-in session holding exactly `permissions`, plus organization/user-directory fakes. */
export function provideTestSession(
  permissions: readonly string[],
  user: Partial<CurrentUser> = {},
): Provider[] {
  const current: CurrentUser = {
    id: 'd0000000-0000-0000-0000-000000000001',
    userName: 'demo.user',
    displayName: 'Demo User',
    permissions: new Set(permissions),
    ...user,
  };
  return [
    {
      provide: SessionFacade,
      useValue: {
        user: signal(current),
        can: (permission: string) => current.permissions.has(permission),
      },
    },
    {
      provide: ORGANIZATION_SETTINGS_PORT,
      useValue: {
        get: async () =>
          success({
            displayName: 'Demo',
            baseCurrency: 'BRL',
            timeZone: 'America/Sao_Paulo',
            supportedCurrencies: ['BRL', 'USD', 'EUR'],
          }),
      },
    },
    { provide: USER_DIRECTORY_PORT, useValue: { list: async () => success([]) } },
  ];
}

const arrive: FilePort['upload'] = async (file) =>
  success({ id: `file-${file.name}`, fileName: file.name, mediaType: '', length: file.size });

/** Files that always arrive unless `upload` says otherwise; an uploaded one gets the id `file-` plus its name. */
export function provideTestFiles(upload = arrive): Provider {
  const port: FilePort = { upload, download: async () => success(undefined) };
  return { provide: FILE_PORT, useValue: port };
}

/** Chooses files in the first file picker under `root`. */
export function chooseFiles(root: HTMLElement, ...names: string[]) {
  const input = find<HTMLInputElement>(root, 'input[type=file]');
  const files = names.map((name) => new File(['abc'], name));
  Object.defineProperty(input, 'files', { configurable: true, value: files });
  input.dispatchEvent(new Event('change'));
}

export interface Deferred<T> {
  readonly promise: Promise<T>;
  resolve(value: T): void;
}

export function deferred<T>(): Deferred<T> {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((done) => (resolve = done));
  return { promise, resolve };
}

export function page<T>(items: readonly T[]): Page<T> {
  return { items, page: 1, pageSize: 100, totalItems: items.length, totalPages: 1 };
}

/** Lets pending microtasks (resolved fakes) and change detection settle. */
export async function settle(fixture: { whenStable(): Promise<unknown>; detectChanges(): void }) {
  for (let round = 0; round < 3; round++) {
    await new Promise((done) => setTimeout(done, 0));
    fixture.detectChanges();
    await fixture.whenStable();
  }
}

export function text(element: Element | null | undefined) {
  return (element?.textContent ?? '').replace(/\s+/g, ' ').trim();
}

/** A failed port answer with a stable problem code. */
export function problem(kind: ApplicationError['kind'], code: string) {
  return failure({ kind, code });
}

export function find<T extends HTMLElement = HTMLElement>(root: HTMLElement, selector: string): T {
  const element = root.querySelector<T>(selector);
  if (!element) throw new Error(`No element matches ${selector}`);
  return element;
}

/** The first button or link whose visible text is exactly `label`; `undefined` when it is not offered. */
export function action(root: HTMLElement, label: string) {
  return [...root.querySelectorAll<HTMLButtonElement>('button, a')].find(
    (element) => text(element) === label,
  );
}

export function click(root: HTMLElement, label: string) {
  const element = action(root, label);
  if (!element) throw new Error(`No action is labelled ${label}`);
  element.click();
}

export function type(root: HTMLElement, selector: string, value: string) {
  const element = find<HTMLInputElement>(root, selector);
  element.value = value;
  element.dispatchEvent(new Event('input', { bubbles: true }));
  element.dispatchEvent(new Event('change', { bubbles: true }));
}

export function submit(root: HTMLElement, selector = 'form') {
  find(root, selector).dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
}
