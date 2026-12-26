// Plain language for the screens: defect names, one-sentence explanations, the verdict line,
// and the "receipt says / database says" view of a step's payment. Pure functions only.
import { Issue, IssueGroup, Report, RunEntry, Side, Step, StepClass, Violation } from '../report';
import { newViolations, violationsOf } from './issues';
import { allocationStory, dollars, ordersOff, totals } from './money';
import { isObject, jsonText } from './receipts';

/** The fields a violation and an issue share. */
export type Finding = Pick<Violation, 'side' | 'rule' | 'key' | 'field' | 'expected' | 'actual' | 'message'>;

const LABELS: Record<string, string> = {
  orderId: 'order ID',
  customerId: 'customer ID',
  paymentId: 'payment ID',
  paymentReference: 'payment reference',
  tier: 'tier',
  subtotalCents: 'subtotal',
  discountCents: 'discount',
  totalCents: 'total',
};

export const fieldLabel = (field: string) => LABELS[field] ?? field;

const isMoney = (field: string) => field === 'cents' || field.endsWith('Cents');

/** A value as people read it: amounts in cents as dollars, everything else as it is. */
export function shown(field: string, value: string | null): string {
  if (value === null) return 'nothing';
  return isMoney(field) && /^-?\d+$/.test(value) ? dollars(Number(value)) : value;
}

const lowerFirst = (text: string) => text.charAt(0).toLowerCase() + text.slice(1);

/** The plain name of a defect. `first` is one of its issues, which settles the wording for some rules. */
export function defectName(group: Pick<IssueGroup, 'rule' | 'field'>, first?: Pick<Issue, 'expected' | 'actual'>): string {
  switch (group.rule) {
    case 'CAPTURE_OWNER':
      return 'Payment recorded on the wrong order';
    case 'CAPTURE_AMOUNT':
      return 'Payment captured for the wrong amount';
    case 'CAPTURE_COUNT':
      return first?.actual === '0' ? 'Payment not recorded' : 'Payment captured more than once';
    case 'UNEXPECTED_CAPTURE':
      return 'Capture for a payment nobody requested';
    case 'ORDER_STATE':
      if (group.field === 'exists') return first?.expected === 'true' ? 'Order not recorded' : 'Order recorded that was never requested';
      if (group.field === 'count') return 'Order recorded more than once';
      return `Wrong ${fieldLabel(group.field)} stored on the order`;
    case 'RECEIPT_CONTRACT':
      if (group.field === 'body') return 'Reply is not a valid receipt';
      if (first?.actual === null) return `Receipt missing the ${fieldLabel(group.field)}`;
      if (first?.expected === null) return `Receipt has an extra ${group.field} field`;
      return `Receipt shows the wrong ${fieldLabel(group.field)}`;
    case 'RECEIPT_METADATA':
      return group.field === 'receiptId' ? 'Receipt ID missing or malformed' : 'Receipt timestamp missing or not UTC';
    case 'HTTP_STATUS':
      return 'Request answered with an error instead of a receipt';
    case 'RETRY_WROTE':
      return 'Repeated request wrote to the ledger again';
    case 'UNEXPECTED_CHANGE':
      return `Unexpected write to the ${group.field} table`;
    default:
      return `${group.rule} on ${group.field}`;
  }
}

/** How many keys a defect hit, named for what they are: payments or orders. */
export function keyCount(rule: string, count: number): string {
  const noun = rule.startsWith('CAPTURE_') || rule === 'UNEXPECTED_CAPTURE' ? 'payment' : 'order';
  return `${count} ${noun}${count === 1 ? '' : 's'}`;
}

const operation = (actual: string | null) =>
  ({ I: 'insert', U: 'update', D: 'delete' })[actual?.charAt(0) ?? ''] ?? 'change';

/** One finding as a sentence. */
export function explain(f: Finding): string {
  const { side, key, field, expected: e, actual: a } = f;
  switch (f.rule) {
    case 'CAPTURE_OWNER':
      return `${side} recorded payment ${key} on order ${a} instead of ${e}.`;
    case 'CAPTURE_AMOUNT':
      return `${side} captured ${shown('cents', a)} for payment ${key} instead of ${shown('cents', e)}.`;
    case 'CAPTURE_COUNT':
      return a === '0' ? `${side} recorded no capture for payment ${key}.` : `${side} captured payment ${key} ${a} times instead of once.`;
    case 'UNEXPECTED_CAPTURE':
      return `${side} recorded a capture for ${key}, a payment nobody requested.`;
    case 'ORDER_STATE':
      if (field === 'exists') return e === 'true' ? `${side} has no record of order ${key}.` : `${side} recorded order ${key}, which was never requested.`;
      if (field === 'count') return `${side} recorded order ${key} ${a} times.`;
      return `${side} stored ${fieldLabel(field)} ${shown(field, a)} on order ${key} instead of ${shown(field, e)}.`;
    case 'RECEIPT_CONTRACT':
      if (field === 'body') {
        const what = a === 'empty' ? 'an empty body' : a === 'invalid JSON' ? 'something that is not JSON' : 'something that is not a receipt';
        return `${side} replied to ${key} with ${what}.`;
      }
      if (a === null) return `${side}'s receipt for ${key} is missing the ${fieldLabel(field)}.`;
      if (e === null) return `${side}'s receipt for ${key} has an extra field, ${field}.`;
      return `${side}'s receipt for ${key} shows ${fieldLabel(field)} ${shown(field, a)} instead of ${shown(field, e)}.`;
    case 'RECEIPT_METADATA':
      return `${side}'s receipt for ${key} has no valid ${field === 'receiptId' ? 'receipt ID' : 'UTC timestamp'}.`;
    case 'HTTP_STATUS':
      return `${side} answered ${key} with HTTP ${a} instead of a receipt.`;
    case 'RETRY_WROTE':
      return `${side} wrote to the ledger again when order ${key} was repeated.`;
    case 'UNEXPECTED_CHANGE':
      return `${side} made an unexpected ${operation(a)} in ${field}, under order ${key}.`;
    default:
      return f.message;
  }
}

export interface Headline {
  /** The verdict sentence, read first. */
  sentence: string;
  /** What else to know at a glance: the receipts and the main finding. */
  detail: string;
}

function ordersHolding(off: number, total: number): string {
  if (off === total && total === 2) return 'both orders hold';
  if (off === total && total > 2) return `all ${total} orders hold`;
  return `${off} ${off === 1 ? 'order holds' : 'orders hold'}`;
}

const REPLY_RULES = ['RECEIPT_CONTRACT', 'RECEIPT_METADATA', 'HTTP_STATUS'];

/** The run in one sentence, plus a second line with the receipts and the main finding. */
export function headline(report: Report): Headline {
  const rows = report.summary.centsByOrder;
  const sum = totals(rows);
  const story = allocationStory(rows);
  const groups = report.summary.groups;

  let sentence: string;
  if (report.verdict === 'Passed') sentence = 'Every order reconciles, and both systems agree at every step.';
  else if (story === 'totals match, allocation differs')
    sentence = `Totals match, but ${ordersHolding(ordersOff(rows).length, rows.length)} the wrong amount.`;
  else if (story === 'totals differ')
    sentence = sum.modern !== sum.expected
      ? `The totals differ: modern holds ${dollars(sum.modern)} where ${dollars(sum.expected)} was expected.`
      : `The totals differ: legacy holds ${dollars(sum.legacy)} where ${dollars(sum.expected)} was expected.`;
  else if (report.verdict === 'Inconclusive') sentence = 'Shadow could not finish judging this run.';
  else if (groups.length && groups.every((g) => REPLY_RULES.includes(g.rule)))
    sentence = 'Every order holds the right amount, but the replies are wrong.';
  else sentence = `Every order holds the right amount, but ${groups.length} ${groups.length === 1 ? 'problem was' : 'problems were'} found.`;

  const parts: string[] = [];
  const replies = report.steps.map((s) => s.check.receiptsMatch);
  const lost = replies.filter((m) => m === null).length;
  const differ = replies.filter((m) => m === false).length;
  if (differ === 0 && lost === 0)
    parts.push(
      report.verdict === 'Blocked'
        ? 'Both systems sent the same receipts at every step, so checking receipts alone would have passed this migration.'
        : 'Both systems sent the same receipts at every step.',
    );
  else if (differ > 0) parts.push(`The receipts differed at ${differ} of ${replies.length} steps.`);
  if (lost > 0) parts.push(`${lost} ${lost === 1 ? 'reply was' : 'replies were'} lost.`);
  if (groups.length) {
    const first = report.summary.issues.find((i) => i.group === groups[0].id);
    parts.push(`The main finding: ${lowerFirst(defectName(groups[0], first))}, from ${groups[0].firstStep}.`);
  }
  return { sentence, detail: parts.join(' ') };
}

const CLASS_LABELS: Record<StepClass, string> = {
  Passed: 'Passed',
  MigrationRegression: 'Migration regression',
  LegacyDefectFixed: 'Legacy defect fixed',
  SharedViolation: 'Shared violation',
  NeedsReview: 'Needs review',
  Inconclusive: 'Inconclusive',
};

const CLASS_MEANINGS: Record<StepClass, string> = {
  Passed: 'Both systems met the contract.',
  MigrationRegression: 'Modern broke the contract where legacy did not.',
  LegacyDefectFixed: 'Legacy broke the contract and modern does not, so this never blocks.',
  SharedViolation: 'Both systems broke the contract.',
  NeedsReview: 'Both systems met the contract yet still differ, so a person has to look.',
  Inconclusive: 'A reply was lost, so the evidence is incomplete.',
};

/** A step class as words, such as "Migration regression". */
export const classLabel = (value: string) => CLASS_LABELS[value as StepClass] ?? value;

/** What a step class means, in one sentence. */
export const classMeaning = (value: string) => CLASS_MEANINGS[value as StepClass] ?? '';

// Which finding a step's one-line summary leads with: the money and the ledger first.
const PRIORITY = ['CAPTURE_OWNER', 'CAPTURE_AMOUNT', 'CAPTURE_COUNT', 'UNEXPECTED_CAPTURE', 'ORDER_STATE',
  'RETRY_WROTE', 'HTTP_STATUS', 'RECEIPT_CONTRACT', 'RECEIPT_METADATA', 'UNEXPECTED_CHANGE'];
const rank = (rule: string) => (PRIORITY.indexOf(rule) + PRIORITY.length + 1) % (PRIORITY.length + 1);

/** What went wrong at one step, in one line. */
export function stepHeadline(step: Step): string {
  const id = step.request.requestId;
  const fresh = [...newViolations(step)].sort((a, b) => rank(a.rule) - rank(b.rule));
  if (fresh.length) {
    const more = fresh.length - 1;
    return explain(fresh[0]) + (more ? ` ${more} more ${more === 1 ? 'finding' : 'findings'} below.` : '');
  }
  const lostSide = !step.check.modernReplied ? 'Modern' : !step.check.legacyReplied ? 'Legacy' : null;
  if (lostSide) {
    const missing = (lostSide === 'Modern' ? step.check.modernMissingRows : step.check.legacyMissingRows).length > 0;
    return `${lostSide}'s reply to ${id} was lost, ${missing ? 'and the rows it should have written are missing.' : 'but its ledger is correct.'}`;
  }
  const carried = violationsOf(step).length;
  if (carried) return `Nothing new went wrong at ${id}. ${carried} earlier ${carried === 1 ? 'problem is' : 'problems are'} still in the ledger.`;
  return `Both systems handled ${id} correctly.`;
}

export type CellState = 'ok' | 'wrong' | 'unknown';

/** One value as the evidence shows it. A wrong value carries what it should have been, when known. */
export interface Cell {
  text: string;
  state: CellState;
  expected?: string;
}

export interface PaymentLine {
  label: string;
  /** Null where a receipt has nothing to say, such as how many times a payment was captured. */
  receipt: Cell | null;
  database: Cell;
}

export interface PaymentView {
  side: Side;
  lines: PaymentLine[];
}

// Receipt fields that are also stored on the order, so both columns have something to show.
const ORDER_FIELDS: Record<string, 'customerId' | 'paymentReference' | 'tier' | 'subtotalCents' | 'discountCents'> = {
  customerId: 'customerId',
  paymentId: 'paymentReference',
  subtotalCents: 'subtotalCents',
  discountCents: 'discountCents',
};

/**
 * What each side's receipt says about this step's payment, next to what its database says.
 * A value is wrong only when Shadow found a violation for it, and then it carries the expected
 * value from that violation. Modern comes first, because it is the system under test.
 */
export function paymentView(step: Step): PaymentView[] {
  return (['Modern', 'Legacy'] as Side[]).map((side) => ({ side, lines: linesFor(step, side) }));
}

function linesFor(step: Step, side: Side): PaymentLine[] {
  const seen = side === 'Modern' ? step.modern : step.legacy;
  const violations = side === 'Modern' ? step.check.modernViolations : step.check.legacyViolations;
  const missingRows = side === 'Modern' ? step.check.modernMissingRows : step.check.legacyMissingRows;
  const { orderId, paymentId } = step.request;
  const found = (rule: string, key: string, field: string) =>
    violations.find((v) => v.rule === rule && v.key === key && v.field === field);
  const captures = seen.state.captures.filter((c) => c.paymentId === paymentId);
  const order = seen.state.orders.find((o) => o.orderId === orderId);
  const receipt = isObject(seen.receipt) ? seen.receipt : null;
  const notRecorded = missingRows.some((row) => row.startsWith(`${paymentId}:`));

  const receiptSays = (field: string): Cell => {
    if (!receipt) return seen.transportError ? { text: 'no reply', state: 'unknown' } : { text: 'not a receipt', state: 'wrong' };
    const v = found('RECEIPT_CONTRACT', orderId, field);
    if (v) return { text: v.actual === null ? 'missing' : shown(field, v.actual), state: 'wrong', expected: shown(field, v.expected) };
    return field in receipt ? { text: shown(field, jsonText(receipt[field])), state: 'ok' } : { text: 'missing', state: 'unknown' };
  };
  const noCapture = (): Cell => (notRecorded ? { text: 'not recorded', state: 'unknown' } : { text: 'no payment', state: 'wrong' });

  const owner = (): Cell => {
    if (!captures.length) return { ...noCapture(), ...(notRecorded ? {} : { expected: orderId }) };
    const text = [...new Set(captures.map((c) => c.orderId))].join(', ');
    const v = found('CAPTURE_OWNER', paymentId, 'orderId');
    return v ? { text, state: 'wrong', expected: v.expected ?? orderId } : { text, state: 'ok' };
  };
  const amount = (): Cell => {
    if (!captures.length) return noCapture();
    const text = captures.map((c) => dollars(c.cents)).join(' + ');
    const v = found('CAPTURE_AMOUNT', paymentId, 'cents');
    return v ? { text, state: 'wrong', expected: shown('cents', v.expected) } : { text, state: 'ok' };
  };

  const lines: PaymentLine[] = [
    { label: 'Order', receipt: receiptSays('orderId'), database: owner() },
    { label: 'Amount', receipt: receiptSays('totalCents'), database: amount() },
  ];
  const count = found('CAPTURE_COUNT', paymentId, 'count');
  if (count && captures.length)
    lines.push({ label: 'Times captured', receipt: null, database: { text: String(captures.length), state: 'wrong', expected: '1' } });

  // Any other receipt field Shadow flagged gets its own line, next to the value stored on the order.
  for (const v of violations.filter((v) => v.rule === 'RECEIPT_CONTRACT' && v.key === orderId)) {
    if (['orderId', 'totalCents', 'body'].includes(v.field)) continue;
    const column = ORDER_FIELDS[v.field];
    const stored = column && order ? String(order[column]) : null;
    const wrongStored = column ? found('ORDER_STATE', orderId, column) : undefined;
    lines.push({
      label: fieldLabel(v.field).replace(/^./, (c) => c.toUpperCase()),
      receipt: { text: v.actual === null ? 'missing' : shown(v.field, v.actual), state: 'wrong', expected: shown(v.field, v.expected) },
      database: stored === null
        ? { text: '—', state: 'unknown' }
        : wrongStored
          ? { text: shown(column, stored), state: 'wrong', expected: shown(column, wrongStored.expected) }
          : { text: shown(column, stored), state: 'ok' },
    });
  }
  return lines;
}

const VARIANT_TITLES: Record<string, string> = {
  clean: 'Correct migration',
  mispost: 'Payment on the wrong order',
  duplicate: 'Retry charged twice',
  rounding: 'Half-cent rounding',
  'no-gold': 'Missing Gold discount',
  'missing-field': 'Missing customer ID',
};

const VARIANT_SENTENCES: Record<string, string> = {
  clean: 'Modern does exactly what legacy does.',
  mispost: 'Modern records each payment on the wrong order, while receipts and totals still match.',
  duplicate: 'Repeating a request makes modern charge the payment a second time.',
  rounding: 'Modern rounds half-cent Gold discounts down instead of up.',
  'no-gold': 'Modern forgets the 10% Gold discount.',
  'missing-field': 'Modern leaves the customer ID out of every receipt, though the money is right.',
};

const SCENARIO_NAMES: Record<string, string> = {
  'sample-100': '100 generated orders',
  checkout: 'Two orders and a retry',
  gold: 'Two Gold orders',
};

/** The order scenarios are listed in: the larger demo first. */
export const SCENARIO_ORDER = ['sample-100', 'checkout', 'gold'];

export const scenarioName = (scenario: string) => SCENARIO_NAMES[scenario] ?? scenario;

/** The runs grouped by scenario, in SCENARIO_ORDER and then by first appearance; runs keep their order. */
export function groupRuns(runs: RunEntry[]): { scenario: string; runs: RunEntry[] }[] {
  const rank = (scenario: string) => {
    const i = SCENARIO_ORDER.indexOf(scenario);
    return i === -1 ? SCENARIO_ORDER.length : i;
  };
  const scenarios = [...new Set(runs.map((r) => r.scenario))].sort((a, b) => rank(a) - rank(b));
  return scenarios.map((scenario) => ({ scenario, runs: runs.filter((r) => r.scenario === scenario) }));
}

/** A run as a title and one sentence: what it demonstrates and what Shadow decided. */
export function describeRun(entry: RunEntry): { title: string; sentence: string } {
  const decided = entry.verdict === 'Passed' ? 'Shadow passes it.' : entry.verdict === 'Blocked' ? 'Shadow blocks it.' : 'Shadow cannot decide.';
  return {
    title: VARIANT_TITLES[entry.variant] ?? entry.variant,
    sentence: `${VARIANT_SENTENCES[entry.variant] ?? `The ${entry.variant} variant.`} ${decided}`,
  };
}
