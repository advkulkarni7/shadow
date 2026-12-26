import { recorded } from '../../testing/reports';
import { allocationStory, dollars, ordersOff, signedDollars, totals } from './money';

describe('cents by order', () => {
  it('on mispost the totals match but two orders hold the wrong amount', () => {
    const rows = recorded['checkout-mispost'].summary.centsByOrder;
    expect(totals(rows)).toEqual({ expected: 25000, legacy: 25000, modern: 25000 });
    expect(allocationStory(rows)).toBe('totals match, allocation differs');
    expect(ordersOff(rows)).toEqual([
      { orderId: 'ORD-A', expected: 12500, legacy: 12500, modern: 25000 },
      { orderId: 'ORD-B', expected: 12500, legacy: 12500, modern: 0 },
    ]);
  });

  it('tells apart differing totals and a clean ledger', () => {
    expect(allocationStory(recorded['checkout-duplicate'].summary.centsByOrder)).toBe('totals differ');
    expect(allocationStory(recorded['checkout-clean'].summary.centsByOrder)).toBe('all match');
    expect(ordersOff(recorded['checkout-clean'].summary.centsByOrder)).toEqual([]);
  });

  it('formats cents as dollars, with a sign for differences', () => {
    expect(dollars(12500)).toBe('$125.00');
    expect(dollars(476453700)).toBe('$4,764,537.00');
    expect(signedDollars(12500)).toBe('+$125.00');
    expect(signedDollars(-12500)).toBe('−$125.00');
    expect(signedDollars(0)).toBe('$0.00');
  });
});
