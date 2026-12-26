import { lostReply, recorded } from '../../testing/reports';
import { compareLedgers, differentFields, visibleRows } from './ledger';

describe('compareLedgers', () => {
  const mispost = recorded['checkout-mispost'];

  it('lines up the misposted capture by payment and marks it different and changed', () => {
    const ledgers = compareLedgers(mispost.steps[1], mispost.steps[0]);
    const payB = ledgers.captures.find((c) => c.key === 'PAY-B')!;
    expect(payB.legacy).toEqual([{ paymentId: 'PAY-B', orderId: 'ORD-B', cents: 12500 }]);
    expect(payB.modern).toEqual([{ paymentId: 'PAY-B', orderId: 'ORD-A', cents: 12500 }]);
    expect(payB.differs).toBe(true);
    expect(payB.changed).toEqual({ legacy: true, modern: true });

    const payA = ledgers.captures.find((c) => c.key === 'PAY-A')!;
    expect(payA.differs).toBe(false);
    expect(payA.changed).toEqual({ legacy: false, modern: false });

    // Both sides recorded order B correctly; only the capture went astray.
    const orderB = ledgers.orders.find((o) => o.key === 'ORD-B')!;
    expect(orderB.differs).toBe(false);
    expect(orderB.changed).toEqual({ legacy: true, modern: true });
  });

  it('shows by default only rows that differ or changed at this step, and all rows on request', () => {
    // REQ-3 is a retry: nothing changes, but the misposted capture still differs.
    const ledgers = compareLedgers(mispost.steps[2], mispost.steps[1]);
    expect(visibleRows(ledgers.captures, false).map((r) => r.key)).toEqual(['PAY-B']);
    expect(visibleRows(ledgers.orders, false)).toEqual([]);
    expect(visibleRows(ledgers.captures, true).map((r) => r.key)).toEqual(['PAY-A', 'PAY-B']);
    expect(visibleRows(ledgers.orders, true).map((r) => r.key)).toEqual(['ORD-A', 'ORD-B']);
  });

  it('compares with empty ledgers at the first step, so every row is new there', () => {
    const ledgers = compareLedgers(mispost.steps[0]);
    expect(ledgers.orders.map((o) => o.changed)).toEqual([{ legacy: true, modern: true }]);
  });

  it('a duplicate capture differs even though its owner and amount are right', () => {
    const duplicate = recorded['checkout-duplicate'];
    const payB = compareLedgers(duplicate.steps[2], duplicate.steps[1]).captures.find((c) => c.key === 'PAY-B')!;
    expect(payB.legacy.length).toBe(1);
    expect(payB.modern.length).toBe(2);
    expect(payB.differs).toBe(true);
    expect(payB.changed).toEqual({ legacy: false, modern: true });
  });

  it('names the order fields that differ', () => {
    const rounding = recorded['gold-rounding'];
    const orderC = compareLedgers(rounding.steps[0]).orders.find((o) => o.key === 'ORD-C')!;
    expect(orderC.fields).toEqual(['discountCents']);
    expect(differentFields(orderC.legacy, undefined)).toEqual(['row']);
  });

  it('after a lost reply, the order that was never recorded exists on one side only', () => {
    const ledgers = compareLedgers(lostReply.steps[1], lostReply.steps[0]);
    const orderB = ledgers.orders.find((o) => o.key === 'ORD-B')!;
    expect(orderB.modern).toBeUndefined();
    expect(orderB.fields).toEqual(['row']);
    expect(orderB.changed).toEqual({ legacy: true, modern: false });
    const payB = ledgers.captures.find((c) => c.key === 'PAY-B')!;
    expect(payB.modern).toEqual([]);
    expect(payB.differs).toBe(true);
  });
});
