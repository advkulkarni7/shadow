import { recorded } from '../../testing/reports';
import { STRIP_WIDTH, chartOrder, moneyNote, strip, stripScale } from './chart';

const width = (slices: { width: number }[]) => slices.reduce((sum, s) => sum + s.width, 0);
const summary = (run: string) => recorded[run].summary;

describe('the money picture', () => {
  it('draws equal totals as bars of equal length, cut differently', () => {
    const { centsByOrder: rows, centsTotals: totals } = summary('checkout-mispost');
    const expected = strip(rows, 'modernExpected', stripScale(totals));
    const modern = strip(rows, 'modern', stripScale(totals));
    expect(width(expected)).toBeCloseTo(STRIP_WIDTH);
    expect(width(modern)).toBeCloseTo(STRIP_WIDTH);
    expect(expected.map((s) => s.width)).toEqual([500, 500]);
    expect(modern.map((s) => [s.orderId, s.width, s.off])).toEqual([
      ['ORD-A', 1000, true],
      ['ORD-B', 0, true],
    ]);
  });

  it('scales to the largest total, so a larger modern total draws a longer bar', () => {
    const { centsByOrder: rows, centsTotals: totals } = summary('checkout-duplicate');
    expect(stripScale(totals)).toBe(37500);
    expect(width(strip(rows, 'modernExpected', 37500))).toBeCloseTo((25000 / 37500) * STRIP_WIDTH);
    expect(width(strip(rows, 'modern', 37500))).toBeCloseTo(STRIP_WIDTH);
  });

  it('marks a side off only against its own expectation', () => {
    const { centsByOrder: rows, centsTotals: totals } = summary('cutover-clean');
    expect(strip(rows, 'legacy', stripScale(totals)).some((s) => s.off)).toBe(false);
    expect(strip(rows, 'modern', stripScale(totals)).some((s) => s.off)).toBe(false);
  });

  it('puts the orders that are off first, furthest off first', () => {
    const row = (orderId: string, modern: number) => ({ orderId, legacyExpected: 100, legacy: 100, modernExpected: 100, modern });
    expect(chartOrder([row('A', 100), row('B', 101), row('C', 400)]).map((r) => r.orderId)).toEqual(['C', 'B', 'A']);
  });

  it('says in words where the money sits', () => {
    expect(moneyNote(summary('checkout-mispost').centsByOrder)).toBe(
      'ORD-A holds $250.00 in modern; it should hold $125.00. The other order holds nothing.',
    );
    expect(moneyNote(summary('checkout-clean').centsByOrder)).toBe('Modern holds exactly what the contract expects on every order.');
    expect(moneyNote(summary('cutover-clean').centsByOrder)).toBe('Modern holds exactly what the contract expects on every order.');
  });
});
