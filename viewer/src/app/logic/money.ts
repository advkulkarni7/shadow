import { Allocation } from '../report';

export interface Totals {
  expected: number;
  legacy: number;
  modern: number;
}

export function totals(rows: readonly Allocation[]): Totals {
  return rows.reduce(
    (sum, r) => ({ expected: sum.expected + r.expected, legacy: sum.legacy + r.legacy, modern: sum.modern + r.modern }),
    { expected: 0, legacy: 0, modern: 0 },
  );
}

/** Orders where either side holds a different amount than the contract expects. */
export function ordersOff(rows: readonly Allocation[]): Allocation[] {
  return rows.filter((r) => r.legacy !== r.expected || r.modern !== r.expected);
}

/**
 * The one-line story of a ledger: everything matches, the totals match but the money sits on
 * the wrong orders, or the totals themselves differ.
 */
export type AllocationStory = 'all match' | 'totals match, allocation differs' | 'totals differ';

export function allocationStory(rows: readonly Allocation[]): AllocationStory {
  const t = totals(rows);
  if (t.legacy !== t.expected || t.modern !== t.expected) return 'totals differ';
  return ordersOff(rows).length ? 'totals match, allocation differs' : 'all match';
}

export function dollars(cents: number): string {
  return (cents / 100).toLocaleString('en-US', { style: 'currency', currency: 'USD' });
}

/** A difference with its sign, such as "+$125.00" or "−$125.00". Zero is "$0.00". */
export function signedDollars(cents: number): string {
  if (cents === 0) return dollars(0);
  return (cents > 0 ? '+' : '−') + dollars(Math.abs(cents));
}
