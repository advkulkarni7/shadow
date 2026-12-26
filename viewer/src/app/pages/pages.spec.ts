import { Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { lostReply, recorded } from '../../testing/reports';
import { Report } from '../report';
import { Issues } from './issues';
import { Overview } from './overview';
import { StepInspector } from './step';

/** Renders a page with the inputs the router would bind, and returns its DOM. */
async function render<T>(page: Type<T>, inputs: Record<string, unknown>) {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({ imports: [page], providers: [provideRouter([])] });
  const fixture = TestBed.createComponent(page);
  for (const [name, value] of Object.entries(inputs)) fixture.componentRef.setInput(name, value);
  await fixture.whenStable();
  return { fixture, dom: fixture.nativeElement as HTMLElement };
}

const text = (element: Element | null | undefined) => element?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
/** A table row's cells, each read on its own, joined with single spaces. */
const cells = (row: Element) => [...row.children].map(text).join(' ');
const mispost = recorded['checkout-mispost'];
const owner = 'Modern|CAPTURE_OWNER|PAY-B|orderId';

describe('Overview', () => {
  it('shows equal totals with ORD-A over and ORD-B under, and leads to REQ-2', async () => {
    const { dom } = await render(Overview, { report: mispost, run: 'checkout-mispost' });
    expect(text(dom.querySelector('.headline'))).toBe('Blocked Totals match, but both orders hold the wrong amount.');
    const rows = [...dom.querySelectorAll('table.money tbody tr')].map(cells);
    expect(rows).toEqual([
      'ORD-A $125.00 $125.00 ✓ recorded $250.00 +$125.00 over',
      'ORD-B $125.00 $125.00 ✓ recorded $0.00 −$125.00 under',
    ]);
    expect(cells(dom.querySelector('table.money tfoot tr')!)).toBe('Total (2 orders) $250.00 $250.00 ✓ $250.00 ✓');

    const firstStep = dom.querySelector<HTMLAnchorElement>('a[href*="steps/REQ-2"]')!;
    expect(decodeURIComponent(firstStep.href)).toContain(`issue=${owner}`);
    expect([...dom.querySelectorAll('.findings h3')].map(text)).toEqual([
      'Payment recorded on the wrong order',
      'Unexpected write to the Captures table',
    ]);
  });

  it('says when a run stopped early', async () => {
    const { dom } = await render(Overview, { report: lostReply, run: 'lost-reply' });
    expect(text(dom.querySelector('.notice'))).toContain('Stopped after REQ-2');
  });
});

describe('StepInspector', () => {
  it('highlights the misowned capture at REQ-2', async () => {
    const { dom } = await render(StepInspector, { report: mispost, run: 'checkout-mispost', request: 'REQ-2', issue: owner });
    const focused = dom.querySelector<HTMLTableRowElement>('table.ledger tr.focus')!;
    expect(focused.classList).toContain('differs');
    expect(text(focused.cells[0])).toBe('PAY-B differs');
    expect(text(focused.cells[1].querySelector('div'))).toBe('ORD-B · $125.00');
    expect(text(focused.cells[2].querySelector('div'))).toBe('ORD-A · $125.00');
    expect([...focused.querySelectorAll('.tag')].map(text)).toEqual(['differs', 'changed', 'changed']);
    expect(text(dom.querySelector('.violations li.focus'))).toBe(
      'New Modern recorded payment PAY-B on order ORD-A instead of ORD-B. Modern|CAPTURE_OWNER|PAY-B|orderId',
    );
  });

  it('opens with what went wrong, then what each receipt says next to what each database holds', async () => {
    const { dom } = await render(StepInspector, { report: mispost, run: 'checkout-mispost', request: 'REQ-2' });
    expect(text(dom.querySelector('.step-head .headline'))).toBe(
      'Blocked Modern recorded payment PAY-B on order ORD-A instead of ORD-B. 1 more finding below.',
    );
    expect([...dom.querySelectorAll('table.evidence tbody tr')].map(cells)).toEqual([
      'Modern HTTP 200',
      'Order ORD-B ✓ recorded ORD-A should be ORD-B',
      'Amount $125.00 ✓ $125.00 ✓',
      'Legacy HTTP 200',
      'Order ORD-B ✓ ORD-B ✓',
      'Amount $125.00 ✓ $125.00 ✓',
    ]);
    expect(dom.querySelector('table.evidence del')?.textContent).toContain('ORD-A');
  });

  it('shows only differing or changed rows until the full ledger is asked for', async () => {
    const { fixture, dom } = await render(StepInspector, { report: mispost, run: 'checkout-mispost', request: 'REQ-3' });
    const keys = () => [...dom.querySelectorAll('table.ledger tbody th')].map((th) => th.textContent!.trim().split(' ')[0]);
    expect(keys()).toEqual(['PAY-B']);
    const toggle = [...dom.querySelectorAll('button')].find((b) => text(b) === 'Show the full ledger')!;
    toggle.click();
    await fixture.whenStable();
    expect(keys()).toEqual(['ORD-A', 'ORD-B', 'PAY-A', 'PAY-B']);
  });

  it('jumps to the next step with a New issue, skipping steps that only repeat', async () => {
    const atFirst = await render(StepInspector, { report: mispost, run: 'checkout-mispost', request: 'REQ-1' });
    const jump = [...atFirst.dom.querySelectorAll<HTMLAnchorElement>('.pager a')].find((a) => text(a).startsWith('Next new finding'))!;
    expect(jump.href).toContain('steps/REQ-2');
    const atLast = await render(StepInspector, { report: mispost, run: 'checkout-mispost', request: 'REQ-3' });
    expect(text(atLast.dom.querySelector('.pager [aria-disabled="true"]:last-child'))).toBe('Next new finding ⇥');
    expect(text(atLast.dom.querySelector('details summary'))).toBe('1 earlier finding still in the ledger');
  });

  it('filters the step list by class', async () => {
    const { dom } = await render(StepInspector, {
      report: mispost, run: 'checkout-mispost', request: 'REQ-2', stepClass: 'MigrationRegression',
    });
    expect([...dom.querySelectorAll('.step-list .req')].map(text)).toEqual(['REQ-2', 'REQ-3']);
  });

  it('shows a lost reply, receipts that were not compared, missing rows and the stop', async () => {
    const { dom } = await render(StepInspector, { report: lostReply, run: 'lost-reply', request: 'REQ-2' });
    const all = text(dom);
    expect(all).toContain('No reply. TaskCanceledException');
    expect(all).toContain('Receipts not compared: a reply was lost.');
    expect([...dom.querySelectorAll('.side .notice li')].map(text)).toEqual([
      'ORD-B: order not recorded.',
      'PAY-B: capture not recorded.',
    ]);
    expect(all).toContain('The run stopped after this step.');
    const orderB = [...dom.querySelectorAll('table.ledger tr')].find((tr) => text(tr).startsWith('ORD-B'))!;
    expect(text(orderB)).toContain('no order');
  });

  it('shows the raw body when a reply is not JSON, and marks ignored receipt fields', async () => {
    const { dom } = await render(StepInspector, { report: lostReply, run: 'lost-reply', request: 'REQ-1' });
    expect(text(dom.querySelector('pre.body'))).toBe('<html><body>Upstream error</body></html>');
    const receiptId = [...dom.querySelectorAll('table.compact tr')].find((tr) => text(tr).startsWith('receiptId'))!;
    expect(text(receiptId)).toContain('ignored');
  });

  it('marks ignored and differing receipt fields when both receipts can be compared', async () => {
    const { dom } = await render(StepInspector, {
      report: recorded['checkout-missing-field'], run: 'checkout-missing-field', request: 'REQ-1',
    });
    const state = (field: string) =>
      [...dom.querySelectorAll('table.diff tbody tr')].find((tr) => tr.querySelector('th')?.textContent === field)
        ?.getAttribute('data-state');
    expect(state('customerId')).toBe('legacy only');
    expect(state('processedAtUtc')).toBe('ignored');
    expect(state('orderId')).toBe('same');
  });
});

describe('V2 steps', () => {
  it('shows step 0 as each legacy ticket and what the migration made of it', async () => {
    const { dom } = await render(StepInspector, { report: recorded['cutover-truncate-cents'], run: 'cutover-truncate-cents', request: 'MIGRATION' });
    expect(text(dom.querySelector('.step-head h1'))).toContain('step 0 of 5 · Migration');
    expect(text(dom.querySelector('#migration-heading'))).toContain('5 copied, 5 listed as exceptions');
    const row = (key: string) => [...dom.querySelectorAll('table.migration tbody tr')].find((tr) => text(tr.querySelector('th')) === key)!;
    expect(cells(row('ORD-H3'))).toContain('$100.05 − $10.005 = $90.045');
    expect(row('ORD-H3').classList).toContain('differs');
    expect(text(row('ORD-H3'))).toContain('Modern stored discount $10.00 on order ORD-H3 instead of $10.01.');
    expect(text(row('ORD-D2'))).toContain('Listed as an exception: customer ID is missing or not in the current format.');
    expect(row('ORD-H1').classList).not.toContain('differs');
  });

  it('shows a refused request by its reply, and an injected fault', async () => {
    const zero = await render(StepInspector, { report: recorded['rejects-zero-subtotal'], run: 'rejects-zero-subtotal', request: 'REQ-6' });
    expect(text(zero.dom.querySelector('#reply-heading'))).toContain('Invalid request: the contract expects HTTP 400 and no writes');
    expect([...zero.dom.querySelectorAll('table.evidence tbody tr')].map(cells)).toEqual([
      'Modern recorded HTTP 200 should be HTTP 400 recorded 4 rows should be none',
      'Legacy HTTP 400 ✓ none ✓',
    ]);
    const failed = await render(StepInspector, { report: recorded['failures-split-save'], run: 'failures-split-save', request: 'REQ-2' });
    expect(text(failed.dom.querySelector('.fault'))).toBe('Fault injected. Shadow made writing this payment fail, on both sides, for this request only.');
    expect(text(failed.dom.querySelector('.step-head h1'))).toContain('Failed checkout');
  });

  it('marks exactly the characters of a name that changed', async () => {
    const { dom } = await render(StepInspector, { report: recorded['names-garbled-name'], run: 'names-garbled-name', request: 'REQ-7' });
    expect([...dom.querySelectorAll('.violations .diff-removed')].map(text)).toEqual(['removed Ł', 'removed ś']);
    expect([...dom.querySelectorAll('.violations .diff-added')].map(text)).toEqual(['added L', 'added s']);
  });

  it('reads a clean cutover as reconciled, with each side checked against its own amounts', async () => {
    const { dom } = await render(Overview, { report: recorded['cutover-clean'], run: 'cutover-clean' });
    expect(text(dom.querySelector('.headline'))).toBe('Passed Every order reconciles, and both systems agree at every step.');
    expect(text(dom.querySelector('table.money caption'))).toContain('Each side is checked against what it should hold itself');
    expect(dom.querySelector('table.money del')).toBeNull();
  });
});

describe('Issues', () => {
  it('searches by order ID while keeping the group as the headline', async () => {
    const { dom } = await render(Issues, { report: recorded['checkout-missing-field'], run: 'checkout-missing-field', q: 'ORD-B' });
    expect(text(dom.querySelector('[role="status"]'))).toBe('1 of 2 issues, in 1 of 1 groups.');
    const link = dom.querySelector<HTMLAnchorElement>('tbody th a')!;
    expect(text(link)).toBe('ORD-B');
    expect(decodeURIComponent(link.href)).toContain('steps/REQ-2?issue=Modern|RECEIPT_CONTRACT|ORD-B|customerId');
  });
});

describe('every recorded small run and the hand-made report', () => {
  const runs: [string, Report][] = [...Object.entries(recorded), ['lost-reply', lostReply]];

  it.each(runs)('%s opens on every screen and every step', async (run, report) => {
    expect(text((await render(Overview, { report, run })).dom.querySelector('h1'))).toContain(report.variant);
    expect(text((await render(Issues, { report, run })).dom.querySelector('h1'))).toContain(report.variant);
    for (const step of report.steps) {
      const { dom } = await render(StepInspector, { report, run, request: step.request.requestId });
      expect(text(dom.querySelector('.step-head h1'))).toContain(step.request.requestId);
    }
  });
});
