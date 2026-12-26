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

  it('describes each run in a sentence, with its verdict and a link to it', async () => {
    const fixture = TestBed.createComponent(RunList);
    await fixture.whenStable();
    const dom = fixture.nativeElement as HTMLElement;
    const text = (element: Element | null) => element?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
    expect(dom.querySelector('.start a')!.getAttribute('href')).toBe('/runs/sample-100-mispost');
    expect([...dom.querySelectorAll('.group h2')].map(text)).toEqual(['100 generated orders after a cutover sample-100', 'Two orders and a retry checkout']);
    const rows = [...dom.querySelectorAll('.runs li')];
    expect(rows.map((row) => [text(row.querySelector('a')), text(row.querySelector('p')), text(row.querySelector('.verdict-word'))])).toEqual([
      [
        'Payment on the wrong order',
        'Modern records each payment on the wrong order, while receipts and totals still match. Shadow blocks it. sample-100-mispost',
        'Blocked',
      ],
      ['Correct migration', 'Modern does exactly what legacy does. Shadow passes it. checkout-clean', 'Passed'],
    ]);
    expect(rows[0].querySelector('a')!.getAttribute('href')).toBe('/runs/sample-100-mispost');
  });
});
