import { lostReply, recorded } from '../../testing/reports';
import { compareReceipts, jsonText } from './receipts';

const ignored = ['receiptId', 'processedAtUtc'];

describe('compareReceipts', () => {
  it('marks ignored fields as ignored, never as different', () => {
    const rows = compareReceipts({ orderId: 'ORD-A', receiptId: 'one' }, { orderId: 'ORD-A', receiptId: 'two' }, ignored);
    expect(rows).toEqual([
      { field: 'orderId', legacy: 'ORD-A', modern: 'ORD-A', state: 'same' },
      { field: 'receiptId', legacy: 'one', modern: 'two', state: 'ignored' },
    ]);
  });

  it('finds different, missing and extra fields', () => {
    const rows = compareReceipts({ totalCents: 904, customerId: 'CUS-C' }, { totalCents: 905, coupon: 'X' }, ignored)!;
    expect(rows.map((r) => [r.field, r.state])).toEqual([
      ['totalCents', 'different'],
      ['customerId', 'legacy only'],
      ['coupon', 'modern only'],
    ]);
    expect(rows[1].modern).toBeUndefined();
  });

  it('shows strings without quotes and other values as JSON', () => {
    expect(jsonText('ORD-A')).toBe('ORD-A');
    expect(jsonText(12500)).toBe('12500');
    expect(jsonText(null)).toBe('null');
  });

  it('on the missing-field run, customerId exists only on the legacy side', () => {
    const step = recorded['checkout-missing-field'].steps[0];
    const rows = compareReceipts(step.legacy.receipt, step.modern.receipt, ignored)!;
    expect(rows.find((r) => r.field === 'customerId')?.state).toBe('legacy only');
    expect(rows.find((r) => r.field === 'receiptId')?.state).toBe('ignored');
    expect(rows.filter((r) => r.state === 'different')).toEqual([]);
  });

  it('cannot compare when a side has no JSON receipt: an invalid body or a lost reply', () => {
    const [invalidBody, lost] = lostReply.steps;
    expect(compareReceipts(invalidBody.legacy.receipt, invalidBody.modern.receipt, ignored)).toBeNull();
    expect(compareReceipts(lost.legacy.receipt, lost.modern.receipt, ignored)).toBeNull();
  });
});
