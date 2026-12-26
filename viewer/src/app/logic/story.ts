// Plain language for the screens: defect names, one-sentence explanations, the verdict line,
// and the "receipt says / database says" view of a step's payment. Pure functions only.
import { Issue, IssueGroup, MIGRATION, Report, RunEntry, Side, Step, StepClass, Violation } from '../report';
import { newViolations, violationsOf } from './issues';
import { allocationStory, dollars, ordersOff } from './money';
import { isObject, jsonText } from './receipts';

/** The fields a violation and an issue share. */
export type Finding = Pick<Violation, 'side' | 'rule' | 'key' | 'field' | 'expected' | 'actual' | 'message'>;

const LABELS: Record<string, string> = {
  orderId: 'order ID',
  customerId: 'customer ID',
  customerName: 'customer name',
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

/** A step's name in a sentence: step 0 is "the migration", any other step its request ID. */
export const stepName = (requestId: string) => (requestId === MIGRATION ? 'the migration' : requestId);

/** The plain name of a defect. `first` is one of its issues, which settles the wording for some rules. */
export function defectName(
  group: Pick<IssueGroup, 'rule' | 'field'> & { firstStep?: string },
  first?: Pick<Issue, 'expected' | 'actual'>,
): string {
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
      if (group.field === 'exists' && first?.expected === 'true')
        return group.firstStep === MIGRATION ? 'Order not migrated' : 'Order not recorded';
      if (group.field === 'exists') return 'Order recorded that was never requested';
      if (group.field === 'count') return 'Order recorded more than once';
      if (group.field === 'customerName') return 'Customer name stored incorrectly';
      return `Wrong ${fieldLabel(group.field)} stored on the order`;
    case 'RECEIPT_CONTRACT':
      if (group.field === 'body') return 'Reply is not a valid receipt';
      if (first?.actual === null) return `Receipt missing the ${fieldLabel(group.field)}`;
      if (first?.expected === null) return `Receipt has an extra ${group.field} field`;
      return `Receipt shows the wrong ${fieldLabel(group.field)}`;
    case 'RECEIPT_METADATA':
      return group.field === 'receiptId' ? 'Receipt ID missing or malformed' : 'Receipt timestamp missing or not UTC';
    case 'HTTP_STATUS':
      if (first?.expected === '400') return 'Invalid request accepted';
      if (first?.expected === '409') return 'Conflicting request accepted';
      if (first?.expected === '5xx') return 'Failed checkout answered as a success';
      return 'Request answered with an error instead of a receipt';
    case 'RETRY_WROTE':
      return 'Repeated request wrote to the ledger again';
    case 'REJECTED_WROTE':
      return 'Rejected request still wrote data';
    case 'PARTIAL_WRITE':
      return 'Order saved without its payment';
    case 'EXCEPTION_MISSING':
      return 'Row missing after migration';
    case 'EXCEPTION_UNEXPECTED':
      return 'Migration exception listed for the wrong row';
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
      if (field === 'customerName') return `${side} stored the name on order ${key} as “${a}” instead of “${e}”.`;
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
      if (e === '400') return `${side} answered ${key} with HTTP ${a}, though the request is invalid and must get 400.`;
      if (e === '409') return `${side} answered ${key} with HTTP ${a}, though it conflicts with an earlier order and must get 409.`;
      if (e === '5xx') return `${side} answered ${key} with HTTP ${a}, though its payment could not be written.`;
      return `${side} answered ${key} with HTTP ${a} instead of a receipt.`;
    case 'RETRY_WROTE':
      return `${side} wrote to the ledger again when order ${key} was repeated.`;
    case 'REJECTED_WROTE':
      return `${side} wrote ${a} ${a === '1' ? 'row' : 'rows'} for ${key}, a request it had to refuse.`;
    case 'PARTIAL_WRITE':
      return `${side} left ${a} ${a === '1' ? 'row' : 'rows'} behind for ${key} after its payment write failed.`;
    case 'EXCEPTION_MISSING':
      return `${side} left history row ${key} out of the migration without listing it as an exception.`;
    case 'EXCEPTION_UNEXPECTED':
      return f.message.replace(/^[^:]*: /, `${side} `).replace('listed as', 'lists it as');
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
  const sum = report.summary.centsTotals;
  const story = allocationStory(sum, rows);
  const groups = report.summary.groups;

  let sentence: string;
  if (report.verdict === 'Passed') sentence = 'Every order reconciles, and both systems agree at every step.';
  else if (story === 'totals match, allocation differs')
    sentence = `Totals match, but ${ordersHolding(ordersOff(rows).length, rows.length)} the wrong amount.`;
  else if (story === 'totals differ')
    sentence = sum.modern !== sum.modernExpected
      ? `The totals differ: modern holds ${dollars(sum.modern)} where ${dollars(sum.modernExpected)} was expected.`
      : `The totals differ: legacy holds ${dollars(sum.legacy)} where ${dollars(sum.legacyExpected)} was expected.`;
  else if (report.verdict === 'Inconclusive') sentence = 'Shadow could not finish judging this run.';
  else if (groups.length && groups.every((g) => REPLY_RULES.includes(g.rule)))
    sentence = 'Every order holds the right amount, but the replies are wrong.';
  else sentence = `Every order holds the right amount, but ${groups.length} ${groups.length === 1 ? 'problem was' : 'problems were'} found.`;

  const parts: string[] = [];
  // Step 0 has no replies to compare.
  const replies = report.steps.filter((s) => s.check.kind !== 'Migration').map((s) => s.check.receiptsMatch);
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
    parts.push(`The main finding: ${lowerFirst(defectName(groups[0], first))}, from ${stepName(groups[0].firstStep)}.`);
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
  if (step.check.kind === 'Migration' && !newViolations(step).length && !violationsOf(step).length) {
    const modern = step.modern.state;
    return `The migration copied ${modern.orders.length} ${modern.orders.length === 1 ? 'order' : 'orders'} and listed ` +
      `${modern.exceptions.length} dirty ${modern.exceptions.length === 1 ? 'row' : 'rows'} as exceptions, as the contract says.`;
  }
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
  return `Both systems handled ${id} correctly${KIND_ENDINGS[step.check.kind] ?? ''}.`;
}

// How a correctly handled step of each kind ends its one-line summary.
const KIND_ENDINGS: Record<string, string> = {
  Invalid: ': both refused the invalid request and wrote nothing',
  Conflict: ': both refused the conflicting request and wrote nothing',
  Failed: ': its payment write failed, and both answered with an error and wrote nothing',
};

/** A request kind in words. */
export const KIND_NAMES: Record<string, string> = {
  New: 'New order',
  Retry: 'Exact retry',
  Invalid: 'Invalid request',
  Conflict: 'Conflict',
  Failed: 'Failed checkout',
  Migration: 'Migration',
};

/** What a request must get back, for the kinds that get no receipt. */
export const EXPECTED_REPLY: Record<string, string> = {
  Invalid: 'HTTP 400 and no writes',
  Conflict: 'HTTP 409 and no writes',
  Failed: 'any HTTP 5xx and no writes',
};

/** The faults Shadow can inject, in words. */
export const FAULT_NAMES: Record<string, string> = {
  'payment-write-fails': 'Shadow made writing this payment fail',
};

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
const ORDER_FIELDS: Record<string, 'customerId' | 'customerName' | 'paymentReference' | 'tier' | 'subtotalCents' | 'discountCents'> = {
  customerId: 'customerId',
  customerName: 'customerName',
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
  // Only a new order or a retry expects a receipt and a payment. Other steps show their reply instead.
  if (step.check.kind !== 'New' && step.check.kind !== 'Retry') return [];
  return (['Modern', 'Legacy'] as Side[]).map((side) => ({ side, lines: linesFor(step, side) }));
}

function linesFor(step: Step, side: Side): PaymentLine[] {
  const seen = side === 'Modern' ? step.modern : step.legacy;
  const violations = side === 'Modern' ? step.check.modernViolations : step.check.legacyViolations;
  const missingRows = side === 'Modern' ? step.check.modernMissingRows : step.check.legacyMissingRows;
  // A new order or a retry is valid, so both IDs are there.
  const orderId = step.request.orderId!;
  const paymentId = step.request.paymentId!;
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

/** One side's reply to a request that expects no receipt, next to what the contract expects. */
export interface ReplyLine {
  side: Side;
  status: Cell;
  writes: Cell;
}

/** For an invalid request, a conflict or a failed checkout: each side's status and the rows it wrote. */
export function replyView(step: Step): ReplyLine[] {
  const kind = step.check.kind;
  if (kind !== 'Invalid' && kind !== 'Conflict' && kind !== 'Failed') return [];
  const expected = kind === 'Invalid' ? 'HTTP 400' : kind === 'Conflict' ? 'HTTP 409' : 'any HTTP 5xx';
  return (['Modern', 'Legacy'] as Side[]).map((side) => {
    const seen = side === 'Modern' ? step.modern : step.legacy;
    const violations = side === 'Modern' ? step.check.modernViolations : step.check.legacyViolations;
    const status: Cell = seen.transportError
      ? { text: 'no reply', state: 'unknown' }
      : violations.some((v) => v.rule === 'HTTP_STATUS')
        ? { text: `HTTP ${seen.status}`, state: 'wrong', expected }
        : { text: `HTTP ${seen.status}`, state: 'ok' };
    const rows = seen.changedKeys.length;
    const writes: Cell = rows === 0
      ? { text: 'none', state: 'ok' }
      : { text: `${rows} ${rows === 1 ? 'row' : 'rows'}`, state: 'wrong', expected: 'none' };
    return { side, status, writes };
  });
}

const VARIANT_TITLES: Record<string, string> = {
  clean: 'Correct migration',
  mispost: 'Payment on the wrong order',
  duplicate: 'Retry charged twice',
  rounding: 'Half-cent rounding',
  'no-gold': 'Missing Gold discount',
  'missing-field': 'Missing customer ID',
  'zero-subtotal': 'A zero subtotal accepted',
  'garbled-name': 'Names that lose characters',
  'split-save': 'An order saved without its payment',
  'truncate-cents': 'Sub-cent discounts cut off',
  'silent-drop': 'Dirty rows dropped silently',
  'no-backfill': 'Retries not recognized after the cutover',
};

const VARIANT_SENTENCES: Record<string, string> = {
  clean: 'Modern does exactly what legacy does.',
  mispost: 'Modern records each payment on the wrong order, while receipts and totals still match.',
  duplicate: 'Repeating a request makes modern charge the payment a second time.',
  rounding: 'Modern rounds half-cent Gold discounts down instead of up.',
  'no-gold': 'Modern forgets the 10% Gold discount.',
  'missing-field': 'Modern leaves the customer ID out of every receipt, though the money is right.',
  'zero-subtotal': 'Modern accepts an order with a subtotal of 0, an off-by-one in its validation.',
  'garbled-name': 'Modern stores names in a column that loses every character outside Windows-1252.',
  'split-save': 'Modern saves the order before the payment, so a failed payment leaves the order behind.',
  'truncate-cents': 'The migration cuts sub-cent discounts off instead of rounding them half up.',
  'silent-drop': 'The migration leaves dirty rows out without listing them as exceptions.',
  'no-backfill': 'The migration skips modern’s idempotency table, so a retry of an old order goes wrong.',
};

const SCENARIO_NAMES: Record<string, string> = {
  'sample-100': '100 generated orders after a cutover',
  checkout: 'Two orders and a retry',
  gold: 'Two Gold orders',
  rejects: 'Invalid and conflicting requests',
  names: 'Customer names',
  failures: 'A checkout that fails part way',
  cutover: 'A small cutover',
};

/** The order scenarios are listed in: the larger demo first. */
export const SCENARIO_ORDER = ['sample-100', 'cutover', 'checkout', 'gold', 'rejects', 'names', 'failures'];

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
