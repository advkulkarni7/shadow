// Geometry for the money picture: each side's money as one bar, cut into a slice per order.
// Equal totals give equal bars, so "same total, wrong orders" shows as two bars of the same
// length cut differently. Orders that are off come first.
import { Allocation } from '../report';
import { dollars } from './money';

export const STRIP_WIDTH = 1000;

export type StripSide = 'expected' | 'legacy' | 'modern';

export interface Slice {
  orderId: string;
  x: number;
  width: number;
  /** True when this side holds a different amount on this order than expected. */
  off: boolean;
}

const difference = (row: Allocation) => Math.abs(row.modern - row.expected) + Math.abs(row.legacy - row.expected);

/** Orders that are off first, by how far off, then the rest in their usual order. */
export function chartOrder(rows: readonly Allocation[]): Allocation[] {
  const off = rows.filter((r) => difference(r) > 0).sort((a, b) => difference(b) - difference(a));
  return [...off, ...rows.filter((r) => difference(r) === 0)];
}

/** The largest of the three totals, which fills the full width. Negative amounts count as nothing. */
export function stripScale(rows: readonly Allocation[]): number {
  const total = (side: StripSide) => rows.reduce((sum, r) => sum + Math.max(r[side], 0), 0);
  return Math.max(total('expected'), total('legacy'), total('modern'));
}

/** One side's slices, laid end to end in chart order. */
export function strip(rows: readonly Allocation[], side: StripSide, scale = stripScale(rows)): Slice[] {
  let x = 0;
  return chartOrder(rows).map((row) => {
    const width = scale > 0 ? (Math.max(row[side], 0) / scale) * STRIP_WIDTH : 0;
    const slice = { orderId: row.orderId, x, width, off: side !== 'expected' && row[side] !== row.expected };
    x += width;
    return slice;
  });
}

/** One sentence about where the money sits, for under the picture. */
export function moneyNote(rows: readonly Allocation[]): string {
  const off = chartOrder(rows).filter((r) => r.modern !== r.expected);
  if (!off.length) return 'Modern holds exactly what the contract expects on every order.';
  const [worst, ...rest] = off;
  let note = `${worst.orderId} holds ${dollars(worst.modern)} in modern; it should hold ${dollars(worst.expected)}.`;
  if (rest.length) {
    note += rest.every((r) => r.modern === 0)
      ? rest.length === 1 ? ' The other order holds nothing.' : ` The other ${rest.length} orders hold nothing.`
      : ` ${rest.length} more ${rest.length === 1 ? 'order is' : 'orders are'} off.`;
  }
  const legacyOff = rows.filter((r) => r.legacy !== r.expected).length;
  if (legacyOff) note += ` Legacy is off on ${legacyOff} ${legacyOff === 1 ? 'order' : 'orders'} too.`;
  return note;
}
