// Step 0 as rows: each legacy ticket, and what the migration made of it in modern.
import { Capture, MigrationException, Order, Step, Violation } from '../report';

export type Outcome = 'copied' | 'listed' | 'missing' | 'both' | 'extra';

export interface MigrationRow {
  /** The legacy order ID, or modern's for an extra row. */
  key: string;
  legacy?: { order: Order; paid: number };
  modern?: { order: Order; captured?: number };
  listed?: MigrationException;
  outcome: Outcome;
  /** Modern's findings at step 0 about this row: its order, its payment or its exception. */
  problems: Violation[];
}

/**
 * Pairs every legacy ticket with modern's order and exception of the same legacy order ID. A ticket
 * should be copied or listed, never both and never neither; anything in modern without a legacy
 * ticket is extra. Which rows are right is Shadow's verdict, carried in the step's findings.
 */
export function migrationRows(step: Step): MigrationRow[] {
  const legacy = step.legacy.state;
  const modern = step.modern.state;
  const paid = (captures: Capture[], paymentId: string) => captures.find((c) => c.paymentId === paymentId)?.cents;
  const problemsFor = (order?: Order, key?: string) =>
    step.check.modernViolations.filter((v) => v.key === key || (order && (v.key === order.orderId || v.key === order.paymentReference)));

  const rows: MigrationRow[] = legacy.orders.map((order) => {
    const copied = modern.orders.find((o) => o.orderId === order.orderId);
    const listed = modern.exceptions.find((x) => x.legacyKey === order.orderId);
    return {
      key: order.orderId,
      legacy: { order, paid: paid(legacy.captures, order.paymentReference) ?? 0 },
      modern: copied ? { order: copied, captured: paid(modern.captures, copied.paymentReference) } : undefined,
      listed,
      outcome: copied && listed ? 'both' : copied ? 'copied' : listed ? 'listed' : 'missing',
      problems: problemsFor(order, order.orderId),
    };
  });
  const known = new Set(legacy.orders.map((o) => o.orderId));
  for (const order of modern.orders.filter((o) => !known.has(o.orderId)))
    rows.push({ key: order.orderId, modern: { order, captured: paid(modern.captures, order.paymentReference) },
      outcome: 'extra', problems: problemsFor(order, order.orderId) });
  for (const listed of modern.exceptions.filter((x) => !known.has(x.legacyKey)))
    rows.push({ key: listed.legacyKey, listed, outcome: 'extra', problems: problemsFor(undefined, listed.legacyKey) });
  return rows;
}

/** How many tickets were copied and listed, for a one-line summary. */
export function migrationCounts(rows: readonly MigrationRow[]): Record<Outcome, number> {
  const counts: Record<Outcome, number> = { copied: 0, listed: 0, missing: 0, both: 0, extra: 0 };
  for (const row of rows) counts[row.outcome]++;
  return counts;
}
