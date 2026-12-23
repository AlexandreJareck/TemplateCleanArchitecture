import { TestBed } from '@angular/core/testing';
import {
  provideTestRoute,
  provideTestSession,
  provideTestTransloco,
  settle,
  text,
} from '../testing/presentation-test-kit';
import { DashboardPage } from './dashboard.page';
import { StatusPage } from './status.page';

async function links(permissions: readonly string[]) {
  TestBed.configureTestingModule({
    imports: [DashboardPage],
    providers: [
      ...provideTestTransloco('pt-BR'),
      ...provideTestRoute(),
      ...provideTestSession(permissions, { displayName: 'Ana Demo' }),
    ],
  });
  const fixture = TestBed.createComponent(DashboardPage);
  await settle(fixture);
  const root = fixture.nativeElement as HTMLElement;
  return {
    root,
    hrefs: [...root.querySelectorAll('a.card')].map((card) => card.getAttribute('href')),
  };
}

describe('DashboardPage', () => {
  it('greets the user and offers only the shortcuts the permissions allow', async () => {
    const { root, hrefs } = await links(['requisitions.create', 'budget.read']);
    expect(text(root.querySelector('.hero'))).toContain('Ana Demo');
    expect(hrefs).toEqual(['/requisitions/new', '/requisitions/mine', '/budget/allocations']);
  });

  it('offers no shortcut without a matching permission', async () => {
    expect((await links([])).hrefs).toEqual([]);
  });
});

describe('StatusPage', () => {
  it('shows the copy selected by the route and a way back', async () => {
    TestBed.configureTestingModule({
      imports: [StatusPage],
      providers: [...provideTestTransloco(), ...provideTestRoute({}, { key: 'status.forbidden' })],
    });
    const fixture = TestBed.createComponent(StatusPage);
    await settle(fixture);
    const root = fixture.nativeElement as HTMLElement;
    expect(text(root.querySelector('h1'))).toBe('status.forbidden.title');
    expect(root.querySelector('a')?.getAttribute('href')).toBe('/');
  });
});
