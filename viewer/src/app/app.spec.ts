import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { App } from './app';
import { RunList } from './pages/run-list';
import { RunEntry } from './report';
import { RunStore } from './run-store';

const runs: RunEntry[] = [
  { scenario: 'checkout', variant: 'clean', verdict: 'Passed', file: 'checkout-clean.json' },
  { scenario: 'sample-100', variant: 'mispost', verdict: 'Blocked', file: 'sample-100-mispost.json' },
];

/** The run list comes from index.json alone; no report is loaded to show it. */
const store = { runs: signal(runs), error: signal<string | null>(null), loadList: () => {}, open: () => Promise.reject() };

describe('App', () => {
  beforeEach(() =>
    TestBed.configureTestingModule({
      imports: [App, RunList],
      providers: [provideRouter([]), { provide: RunStore, useValue: store }],
    }),
  );

  it('offers every run in the picker', async () => {
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const dom = fixture.nativeElement as HTMLElement;
    expect(dom.querySelector('.brand')?.textContent).toBe('Shadow');
    const options = [...dom.querySelectorAll('.picker option')].map((o) => o.textContent!.trim());
    expect(options).toEqual(['Choose a run…', 'checkout / clean · Passed', 'sample-100 / mispost · Blocked']);
  });

  it('lists the runs with their verdicts and links to each', async () => {
    const fixture = TestBed.createComponent(RunList);
    await fixture.whenStable();
    const rows = [...(fixture.nativeElement as HTMLElement).querySelectorAll('tbody tr')];
    const cells = (row: Element) => [...row.children].map((c) => c.textContent!.trim()).join(' ');
    expect(rows.map(cells)).toEqual([
      'checkout-clean checkout clean Passed',
      'sample-100-mispost sample-100 mispost Blocked',
    ]);
    expect(rows[1].querySelector('a')!.getAttribute('href')).toBe('/runs/sample-100-mispost');
  });
});
