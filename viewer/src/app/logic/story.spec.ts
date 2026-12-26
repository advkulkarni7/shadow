import { lostReply, recorded } from '../../testing/reports';
import { classLabel, classMeaning, defectName, describeRun, explain, groupRuns, headline, paymentView, stepHeadline } from './story';

const mispost = recorded['checkout-mispost'];
const names = (key: string) =>
  recorded[key].summary.groups.map((g) => defectName(g, recorded[key].summary.issues.find((i) => i.group === g.id)));

describe('plain defect names', () => {
  it('names every defect in the recorded runs', () => {
    expect(names('checkout-mispost')).toEqual(['Payment recorded on the wrong order', 'Unexpected write to the Captures table']);
    expect(names('checkout-duplicate')).toEqual(['Payment captured more than once', 'Repeated request wrote to the ledger again']);
    expect(names('checkout-missing-field')).toEqual(['Receipt missing the customer ID']);
    expect(names('gold-rounding')).toEqual([
      'Receipt shows the wrong discount',
      'Receipt shows the wrong total',
      'Wrong discount stored on the order',
      'Payment captured for the wrong amount',
    ]);
    expect(names('checkout-clean')).toEqual([]);
  });

  it('explains a finding in one sentence, with amounts in dollars', () => {
    const [owner] = mispost.steps[1].check.modernViolations;
    expect(explain(owner)).toBe('Modern recorded payment PAY-B on order ORD-A instead of ORD-B.');
    const discount = recorded['gold-rounding'].steps[0].check.modernViolations.find((v) => v.rule === 'ORDER_STATE')!;
    expect(explain(discount)).toBe('Modern stored discount $1.00 on order ORD-C instead of $1.01.');
    expect(explain(lostReply.steps[0].check.modernViolations[0])).toBe('Modern replied to ORD-A with something that is not JSON.');
  });
});

describe('the verdict line', () => {
  it('says the totals match but the money sits on the wrong orders, and that receipts alone would pass', () => {
    const line = headline(mispost);
    expect(line.sentence).toBe('Totals match, but both orders hold the wrong amount.');
    expect(line.detail).toBe(
      'Both systems sent the same receipts at every step, so checking receipts alone would have passed this migration. ' +
        'The main finding: payment recorded on the wrong order, from REQ-2.',
    );
  });

  it('covers a clean run, differing totals, wrong replies and a lost reply', () => {
    expect(headline(recorded['checkout-clean']).sentence).toBe('Every order reconciles, and both systems agree at every step.');
    expect(headline(recorded['checkout-duplicate']).sentence).toBe('The totals differ: modern holds $375.00 where $250.00 was expected.');
    const missing = headline(recorded['checkout-missing-field']);
    expect(missing.sentence).toBe('Every order holds the right amount, but the replies are wrong.');
    expect(missing.detail).toContain('The receipts differed at 3 of 3 steps.');
    expect(headline(lostReply).detail).toContain('1 reply was lost.');
  });
});

describe('a step in one line', () => {
  it('leads with what went wrong, then says what carries over', () => {
    expect(stepHeadline(mispost.steps[1])).toBe('Modern recorded payment PAY-B on order ORD-A instead of ORD-B. 1 more finding below.');
    expect(stepHeadline(mispost.steps[2])).toBe('Nothing new went wrong at REQ-3. 1 earlier problem is still in the ledger.');
    expect(stepHeadline(mispost.steps[0])).toBe('Both systems handled REQ-1 correctly.');
    expect(stepHeadline(lostReply.steps[1])).toBe("Modern's reply to REQ-2 was lost, and the rows it should have written are missing.");
  });
});

describe('the receipt says, the database says', () => {
  it('shows a matching receipt next to a payment on the wrong order', () => {
    const [modern, legacy] = paymentView(mispost.steps[1]);
    expect(modern.side).toBe('Modern');
    expect(modern.lines).toEqual([
      { label: 'Order', receipt: { text: 'ORD-B', state: 'ok' }, database: { text: 'ORD-A', state: 'wrong', expected: 'ORD-B' } },
      { label: 'Amount', receipt: { text: '$125.00', state: 'ok' }, database: { text: '$125.00', state: 'ok' } },
    ]);
    expect(legacy.lines.every((l) => l.receipt?.state === 'ok' && l.database.state === 'ok')).toBe(true);
  });

  it('adds a line for a second capture and for a receipt field that went wrong', () => {
    const [duplicate] = paymentView(recorded['checkout-duplicate'].steps[2]);
    expect(duplicate.lines[2]).toEqual({ label: 'Times captured', receipt: null, database: { text: '2', state: 'wrong', expected: '1' } });
    const [missing] = paymentView(recorded['checkout-missing-field'].steps[0]);
    expect(missing.lines[2]).toEqual({
      label: 'Customer ID',
      receipt: { text: 'missing', state: 'wrong', expected: 'CUS-A' },
      database: { text: 'CUS-A', state: 'ok' },
    });
  });

  it('marks what a lost reply leaves unknown, and an invalid body as wrong', () => {
    const [lost] = paymentView(lostReply.steps[1]);
    expect(lost.lines[0]).toEqual({ label: 'Order', receipt: { text: 'no reply', state: 'unknown' }, database: { text: 'not recorded', state: 'unknown' } });
    const [invalid] = paymentView(lostReply.steps[0]);
    expect(invalid.lines[0].receipt).toEqual({ text: 'not a receipt', state: 'wrong' });
  });
});

describe('the run list', () => {
  it('describes each run by what it shows and what Shadow decided', () => {
    expect(describeRun({ scenario: 'sample-100', variant: 'mispost', verdict: 'Blocked', file: 'sample-100-mispost.json' })).toEqual({
      title: 'Payment on the wrong order',
      sentence: 'Modern records each payment on the wrong order, while receipts and totals still match. Shadow blocks it.',
    });
    expect(describeRun({ scenario: 'gold', variant: 'clean', verdict: 'Passed', file: 'gold-clean.json' }).sentence)
      .toBe('Modern does exactly what legacy does. Shadow passes it.');
  });

  it('groups runs by scenario, the 100-order demo first', () => {
    const run = (scenario: string, variant: string) => ({ scenario, variant, verdict: 'Passed' as const, file: `${scenario}-${variant}.json` });
    const groups = groupRuns([run('checkout', 'clean'), run('gold', 'clean'), run('sample-100', 'mispost'), run('checkout', 'mispost')]);
    expect(groups.map((g) => [g.scenario, g.runs.map((r) => r.variant)])).toEqual([
      ['sample-100', ['mispost']],
      ['checkout', ['clean', 'mispost']],
      ['gold', ['clean']],
    ]);
  });
});

describe('step classes in words', () => {
  it('names each class and says what it means', () => {
    expect(classLabel('MigrationRegression')).toBe('Migration regression');
    expect(classMeaning('MigrationRegression')).toBe('Modern broke the contract where legacy did not.');
    expect(classMeaning('LegacyDefectFixed')).toBe('Legacy broke the contract and modern does not, so this never blocks.');
    expect(classMeaning('Inconclusive')).toBe('A reply was lost, so the evidence is incomplete.');
  });
});
