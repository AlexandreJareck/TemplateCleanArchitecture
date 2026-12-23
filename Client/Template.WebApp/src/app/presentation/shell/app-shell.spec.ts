import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { TranslocoTestingModule } from '@jsverse/transloco';
import { SessionFacade } from '../state/session.facade';
import { ThemeFacade } from '../state/theme.facade';
import { AppShell } from './app-shell';

@Component({ template: '<h1>page</h1>' })
class Page {}

async function render(url: string, permissions: readonly string[]) {
  TestBed.configureTestingModule({
    imports: [TranslocoTestingModule.forRoot({ langs: { en: {} } })],
    providers: [
      provideRouter([
        { path: '', component: AppShell, children: [{ path: '**', component: Page }] },
      ]),
      {
        provide: SessionFacade,
        useValue: {
          user: signal({ displayName: 'Ana Demo' }),
          can: (permission: string) => permissions.includes(permission),
        },
      },
      { provide: ThemeFacade, useValue: { preference: signal('light'), cycle: () => undefined } },
    ],
  });
  const harness = await RouterTestingHarness.create();
  await harness.navigateByUrl(url);
  harness.detectChanges();
  const host = harness.routeNativeElement!;
  const links = (selector: string) =>
    [...host.querySelectorAll<HTMLAnchorElement>(`${selector} a`)].map((a) => ({
      href: a.getAttribute('href'),
      current: a.getAttribute('aria-current'),
    }));
  return { rail: links('.sidebar nav'), tabs: links('.section-tabs'), quick: links('.tabbar') };
}

describe('AppShell navigation', () => {
  it('groups the permitted pages of a section into one rail entry and shows them as tabs', async () => {
    const { rail, tabs } = await render('/organization/departments?page=2', [
      'organization.read',
      'catalog.read',
    ]);
    expect(rail).toEqual([
      { href: '/', current: null },
      { href: '/organization/departments', current: 'page' },
    ]);
    expect(tabs.map((tab) => tab.href)).toEqual([
      '/organization/departments',
      '/organization/cost-centers',
      '/catalog/categories',
      '/catalog/units',
      '/catalog/items',
    ]);
  });

  it('opens the first permitted page of a section and hides tabs when only one is permitted', async () => {
    const { rail, tabs } = await render('/requisitions/team', ['requisitions.read-team']);
    expect(rail[1]).toEqual({ href: '/requisitions/team', current: 'page' });
    expect(tabs).toEqual([]);
  });

  it('keeps the section highlighted on detail pages without repeating the tabs', async () => {
    const { rail, tabs } = await render('/requisitions/abc', [
      'requisitions.create',
      'requisitions.read-all',
    ]);
    expect(rail).toEqual([
      { href: '/', current: null },
      { href: '/requisitions/mine', current: 'page' },
    ]);
    expect(tabs).toEqual([]);
  });

  it('marks only the dashboard as current on the home page', async () => {
    const { rail } = await render('/', ['suppliers.read']);
    expect(rail).toEqual([
      { href: '/', current: 'page' },
      { href: '/suppliers', current: null },
    ]);
  });

  it('offers the dashboard and the three most used permitted sections in the bottom bar', async () => {
    const { quick } = await render('/approvals/abc', [
      'audit.read',
      'sourcing.rfqs.manage',
      'receiving.receipts.create',
      'approvals.decide',
      'requisitions.create',
    ]);
    expect(quick).toEqual([
      { href: '/', current: null },
      { href: '/requisitions/mine', current: null },
      { href: '/approvals/inbox', current: 'page' },
      { href: '/receiving/queue', current: null },
    ]);
  });

  it('fills the bottom bar with the sections a user has and hides it when there is only one', async () => {
    const reader = await render('/', ['suppliers.read']);
    expect(reader.quick.map((link) => link.href)).toEqual(['/', '/suppliers']);
    TestBed.resetTestingModule();
    expect((await render('/', [])).quick).toEqual([]);
  });
});
