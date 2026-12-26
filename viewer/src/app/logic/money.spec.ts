import { recorded } from '../../testing/reports';
import { allocationStory, centsApart, dollars, ordersOff, signedDollars, totalsMatch } from './money';

const summary = (run: string) => recorded[run].summary;

describe('cents by order', () => {
  it('on mispost the totals match but two orders hold the wrong amount', () => {
    const { centsByOrder: rows, centsTotals: totals } = summary('checkout-mispost');
    expect(totals).toEqual({ legacyExpected: 25000, legacy: 25000, modernExpected: 25000, modern: 25000 });
    expect(allocationStory(totals, rows)).toBe('totals match, allocation differs');
    expect(ordersOff(rows)).toEqual([
      { orderId: 'ORD-A', legacyExpected: 12500, legacy: 12500, modernExpected: 12500, modern: 25000 },
      { orderId: 'ORD-B', legacyExpected: 12500, legacy: 12500, modernExpected: 12500, modern: 0 },
    ]);
  });

  it('tells apart differing totals and a clean ledger', () => {
    const story = (run: string) => allocationStory(summary(run).centsTotals, summary(run).centsByOrder);
    expect(story('checkout-duplicate')).toBe('totals differ');
    expect(story('checkout-clean')).toBe('all match');
    expect(ordersOff(summary('checkout-clean').centsByOrder)).toEqual([]);
  });

  it('compares each side with its own expectation, so a clean cutover is all match', () => {
    const { centsByOrder: rows, centsTotals: totals } = summary('cutover-clean');
    // Legacy keeps its history as written, sub-cent amounts and dirty rows included; modern holds less.
    expect(totals.legacyExpected).not.toBe(totals.modernExpected);
    expect(rows).toContainEqual({ orderId: 'ORD-H3', legacyExpected: 9004.5, legacy: 9004.5, modernExpected: 9004, modern: 9004 });
    expect(totalsMatch(totals)).toBe(true);
    expect(allocationStory(totals, rows)).toBe('all match');
  });

  it('formats cents as dollars exactly, fractions of a cent included, with a sign for differences', () => {
    expect(dollars(12500)).toBe('$125.00');
    expect(dollars(476453700)).toBe('$4,764,537.00');
    expect(dollars(9004.5)).toBe('$90.045');
    expect(dollars(1110.6)).toBe('$11.106');
    expect(dollars(0.5)).toBe('$0.005');
    expect(dollars(-1500)).toBe('-$15.00');
    expect(signedDollars(12500)).toBe('+$125.00');
    expect(signedDollars(-12500)).toBe('−$125.00');
    expect(signedDollars(0)).toBe('$0.00');
    expect(centsApart(1110.6, 1110)).toBe(0.6);
    expect(centsApart(9004.5, 9004.5)).toBe(0);
  });
});
