// Geometry for the money picture: each side's money as one bar, cut into a slice per order.
// Equal totals give equal bars, so "same total, wrong orders" shows as two bars of the same
// length cut differently. Orders that are off come first. Each side is measured against what it
// should hold itself, so a cutover's legitimate differences between legacy and modern never show.
// Widths are drawing geometry only: every amount shown in words comes from the report.
import { Allocation, CentsTotals } from '../report';
import { centsApart, dollars } from './money';

export const STRIP_WIDTH = 1000;

/** The bars: what modern should hold, then what each side holds. */
export type StripSide = 'modernExpected' | 'legacy' | 'modern';

export interface Slice {
  orderId: string;
  x: number;
  width: number;
  /** True when this side holds a different amount on this order than it should. */
  off: boolean;
}

const difference = (row: Allocation) =>
  Math.abs(centsApart(row.modern, row.modernExpected)) + Math.abs(centsApart(row.legacy, row.legacyExpected));

/** Orders that are off first, by how far off, then the rest in their usual order. */
export function chartOrder(rows: readonly Allocation[]): Allocation[] {
  const off = rows.filter((r) => difference(r) > 0).sort((a, b) => difference(b) - difference(a));
  return [...off, ...rows.filter((r) => difference(r) === 0)];
}

/** The largest of the report's totals, which fills the full width. */
export function stripScale(totals: CentsTotals): number {
  return Math.max(totals.modernExpected, totals.legacyExpected, totals.legacy, totals.modern, 0);
}

/** One side's slices, laid end to end in chart order. A negative amount draws as nothing. */
export function strip(rows: readonly Allocation[], side: StripSide, scale: number): Slice[] {
  let x = 0;
  return chartOrder(rows).map((row) => {
    const width = scale > 0 ? (Math.max(row[side], 0) / scale) * STRIP_WIDTH : 0;
    const off = side === 'legacy' ? row.legacy !== row.legacyExpected : side === 'modern' && row.modern !== row.modernExpected;
    const slice = { orderId: row.orderId, x, width, off };
    x += width;
    return slice;
  });
}

/** One sentence about where the money sits, for under the picture. */
export function moneyNote(rows: readonly Allocation[]): string {
  const off = chartOrder(rows).filter((r) => r.modern !== r.modernExpected);
  if (!off.length) return 'Modern holds exactly what the contract expects on every order.';
  const [worst, ...rest] = off;
  let note = `${worst.orderId} holds ${dollars(worst.modern)} in modern; it should hold ${dollars(worst.modernExpected)}.`;
  if (rest.length) {
    note += rest.every((r) => r.modern === 0)
      ? rest.length === 1 ? ' The other order holds nothing.' : ` The other ${rest.length} orders hold nothing.`
      : ` ${rest.length} more ${rest.length === 1 ? 'order is' : 'orders are'} off.`;
  }
  const legacyOff = rows.filter((r) => r.legacy !== r.legacyExpected).length;
  if (legacyOff) note += ` Legacy is off on ${legacyOff} ${legacyOff === 1 ? 'order' : 'orders'} too.`;
  return note;
}
