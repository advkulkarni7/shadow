// The report JSON the runner writes, in camelCase. These types mirror the C# records in
// src/Shadow.Core/Model.cs, whose format was frozen at the backend-v1 tag.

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

export interface Checkout {
  requestId: string;
  orderId: string;
  customerId: string;
  paymentId: string;
  tier: string;
  subtotalCents: number;
}

export interface Order {
  orderId: string;
  customerId: string;
  paymentReference: string;
  tier: string;
  subtotalCents: number;
  discountCents: number;
}

export interface Capture {
  paymentId: string;
  orderId: string;
  cents: number;
}

export interface LedgerState {
  orders: Order[];
  captures: Capture[];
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

export interface Allocation {
  orderId: string;
  expected: number;
  legacy: number;
  modern: number;
}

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
  /** Null when either reply was lost, so the receipts could not be compared. */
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
