import { recorded } from '../../testing/reports';
import { STRIP_WIDTH, chartOrder, moneyNote, strip, stripScale } from './chart';

const width = (slices: { width: number }[]) => slices.reduce((sum, s) => sum + s.width, 0);

describe('the money picture', () => {
  it('draws equal totals as bars of equal length, cut differently', () => {
    const rows = recorded['checkout-mispost'].summary.centsByOrder;
    const expected = strip(rows, 'expected');
    const modern = strip(rows, 'modern');
    expect(width(expected)).toBeCloseTo(STRIP_WIDTH);
    expect(width(modern)).toBeCloseTo(STRIP_WIDTH);
    expect(expected.map((s) => s.width)).toEqual([500, 500]);
    expect(modern.map((s) => [s.orderId, s.width, s.off])).toEqual([
      ['ORD-A', 1000, true],
      ['ORD-B', 0, true],
    ]);
  });

  it('scales to the largest total, so a larger modern total draws a longer bar', () => {
    const rows = recorded['checkout-duplicate'].summary.centsByOrder;
    expect(stripScale(rows)).toBe(37500);
    expect(width(strip(rows, 'expected'))).toBeCloseTo((25000 / 37500) * STRIP_WIDTH);
    expect(width(strip(rows, 'modern'))).toBeCloseTo(STRIP_WIDTH);
  });

  it('puts the orders that are off first, furthest off first', () => {
    const rows = [
      { orderId: 'A', expected: 100, legacy: 100, modern: 100 },
      { orderId: 'B', expected: 100, legacy: 100, modern: 101 },
      { orderId: 'C', expected: 100, legacy: 100, modern: 400 },
    ];
    expect(chartOrder(rows).map((r) => r.orderId)).toEqual(['C', 'B', 'A']);
  });

  it('says in words where the money sits', () => {
    expect(moneyNote(recorded['checkout-mispost'].summary.centsByOrder)).toBe(
      'ORD-A holds $250.00 in modern; it should hold $125.00. The other order holds nothing.',
    );
    expect(moneyNote(recorded['checkout-clean'].summary.centsByOrder)).toBe(
      'Modern holds exactly what the contract expects on every order.',
    );
  });
});
