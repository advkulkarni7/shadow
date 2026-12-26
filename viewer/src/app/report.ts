// The report JSON the runner writes, in camelCase. These types mirror the C# records in
// src/Shadow.Core/Model.cs. Amounts are cents; legacy's history can hold fractions of a cent.

export type Verdict = 'Passed' | 'Blocked' | 'Inconclusive';
export type Side = 'Legacy' | 'Modern';
export type Persistence = 'New' | 'Persisting';
export type StepClass =
  | 'Passed'
  | 'MigrationRegression'
  | 'LegacyDefectFixed'
  | 'SharedViolation'
  | 'NeedsReview'
  | 'Inconclusive';

export const STEP_CLASSES: readonly StepClass[] = [
  'Passed',
  'MigrationRegression',
  'LegacyDefectFixed',
  'SharedViolation',
  'NeedsReview',
  'Inconclusive',
];

/** One line of examples/index.json. */
export interface RunEntry {
  scenario: string;
  variant: string;
  verdict: Verdict;
  file: string;
}

/** A request. A null field was left out of it. Step 0, the migration, has only its requestId, MIGRATION. */
export interface Checkout {
  requestId: string;
  orderId: string | null;
  customerId: string | null;
  paymentId: string | null;
  tier: string | null;
  subtotalCents: number | null;
  customerName: string | null;
  /** A fault Shadow injected for this request, such as payment-write-fails. Never sent to the apps. */
  fault: string | null;
}

/** The name of step 0. */
export const MIGRATION = 'MIGRATION';

export interface Order {
  orderId: string;
  customerId: string;
  paymentReference: string;
  tier: string;
  subtotalCents: number;
  discountCents: number;
  customerName: string;
}

export interface Capture {
  paymentId: string;
  orderId: string;
  cents: number;
}

/** A legacy ticket the migration left out of modern, as modern's MigrationExceptions table lists it. */
export interface MigrationException {
  legacyKey: string;
  reason: string;
}

export interface LedgerState {
  orders: Order[];
  captures: Capture[];
  /** Only in modern, after a migration. */
  exceptions: MigrationException[];
  totalCents: number;
}

export interface ChangedKey {
  table: string;
  key: string;
  operation: string;
  version: number;
  previousOwner: string | null;
  currentOwner: string | null;
}

/** One side's evidence for one step. Status 0 with a transportError means no reply arrived. */
export interface Observation {
  status: number;
  body: string;
  /** The parsed body: a JSON value, or null when the body was empty or not valid JSON. */
  receipt: unknown;
  transportError: string | null;
  state: LedgerState;
  startVersion: number;
  endVersion: number;
  changedKeys: ChangedKey[];
}

/** Cents on one order: what each side should hold and what it holds. */
export interface Allocation {
  orderId: string;
  legacyExpected: number;
  legacy: number;
  modernExpected: number;
  modern: number;
}

/** The same amounts summed by the runner in exact decimals. */
export interface CentsTotals {
  legacyExpected: number;
  legacy: number;
  modernExpected: number;
  modern: number;
}

/** What the contract expects a request to be. */
export type RequestKind = 'New' | 'Retry' | 'Invalid' | 'Conflict' | 'Failed' | 'Migration';

export interface Violation {
  side: Side;
  rule: string;
  key: string;
  field: string;
  expected: string | null;
  actual: string | null;
  message: string;
  orders: string[];
  fingerprint: string;
  persistence: Persistence;
}

export interface Assessment {
  kind: RequestKind;
  /** Null when either reply was lost, so the receipts could not be compared, and at step 0, which has no replies. */
  receiptsMatch: boolean | null;
  stateMatches: boolean;
  byOrder: Allocation[];
  legacyReplied: boolean;
  modernReplied: boolean;
  legacyViolations: Violation[];
  modernViolations: Violation[];
  /** Rows a new order should have written that are missing after a lost reply. Not violations. */
  legacyMissingRows: string[];
  modernMissingRows: string[];
  classification: StepClass;
  verdict: Verdict;
}

export interface Step {
  request: Checkout;
  legacy: Observation;
  modern: Observation;
  check: Assessment;
}

export interface Issue {
  fingerprint: string;
  side: Side;
  rule: string;
  key: string;
  field: string;
  expected: string | null;
  actual: string | null;
  message: string;
  firstStep: string;
  lastStep: string;
  stepCount: number;
  orders: string[];
  /** The id of the IssueGroup this issue belongs to. */
  group: string;
}

export interface IssueGroup {
  id: string;
  side: Side;
  rule: string;
  field: string;
  keys: string[];
  issueCount: number;
  firstStep: string;
  example: string;
}

export interface Summary {
  stepsByClassification: Record<StepClass, number>;
  groups: IssueGroup[];
  issues: Issue[];
  affectedOrders: string[];
  centsByOrder: Allocation[];
  legacyDefectsFixed: string[];
  centsTotals: CentsTotals;
}

export interface Report {
  scenario: string;
  variant: string;
  verdict: Verdict;
  ignoredReceiptFields: string[];
  steps: Step[];
  summary: Summary;
  /** Why the run ended before its last request because evidence was missing. */
  stopped: string | null;
  /** A failure of Shadow itself, which also ended the run early. */
  error: string | null;
}

/** A run's URL id is its report file name without ".json". */
export const runId = (file: string) => file.replace(/\.json$/, '');
export const fileOf = (id: string) => `${id}.json`;

/** The fingerprint of an issue group's first issue: side|rule|key|field. */
export const firstFingerprint = (group: IssueGroup) =>
  `${group.side}|${group.rule}|${group.keys[0]}|${group.field}`;
