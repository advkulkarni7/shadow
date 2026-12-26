import { Allocation, CentsTotals } from '../report';

// Money as the report carries it: cents per order, each side with what it should hold, and the
// totals the runner summed in exact decimals. Nothing here adds amounts up, because legacy's
// history can hold fractions of a cent, which JavaScript numbers cannot sum exactly.

/** Orders where a side holds a different amount than it should. Each side has its own expectation. */
export function ordersOff(rows: readonly Allocation[]): Allocation[] {
  return rows.filter((r) => r.legacy !== r.legacyExpected || r.modern !== r.modernExpected);
}

/** Whether legacy and modern each hold what they should, according to the report's totals. */
export function totalsMatch(totals: CentsTotals): boolean {
  return totals.legacy === totals.legacyExpected && totals.modern === totals.modernExpected;
}

/**
 * The one-line story of a ledger: everything matches, the totals match but the money sits on
 * the wrong orders, or the totals themselves differ.
 */
export type AllocationStory = 'all match' | 'totals match, allocation differs' | 'totals differ';

export function allocationStory(totals: CentsTotals, rows: readonly Allocation[]): AllocationStory {
  if (!totalsMatch(totals)) return 'totals differ';
  return ordersOff(rows).length ? 'totals match, allocation differs' : 'all match';
}

/**
 * Cents as dollars, exactly: 12500 is "$125.00" and 9004.5 is "$90.045". It is built from the
 * number's digits, never by dividing, so a fraction of a cent is shown as it is.
 */
export function dollars(cents: number): string {
  const [whole, fraction = ''] = Math.abs(cents).toString().split('.');
  const digits = whole.padStart(3, '0');
  const units = Number(digits.slice(0, -2)).toLocaleString('en-US');
  return `${cents < 0 ? '-' : ''}$${units}.${digits.slice(-2)}${fraction}`;
}

/**
 * How far one amount is from another, in cents. Amounts carry at most two decimal places of a
 * cent (legacy keeps dollars to four places), so rounding to that precision makes it exact.
 */
export function centsApart(amount: number, expected: number): number {
  return Math.round((amount - expected) * 100) / 100;
}

/** A difference with its sign, such as "+$125.00" or "−$125.00". Zero is "$0.00". */
export function signedDollars(cents: number): string {
  if (cents === 0) return dollars(0);
  return (cents > 0 ? '+' : '−') + dollars(Math.abs(cents));
}
