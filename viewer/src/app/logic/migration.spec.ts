import { recorded } from '../../testing/reports';
import { migrationCounts, migrationRows } from './migration';

const zero = (run: string) => recorded[run].steps[0];

describe('step 0 as rows', () => {
  it('pairs every legacy ticket with what the migration made of it', () => {
    const rows = migrationRows(zero('cutover-clean'));
    expect(migrationCounts(rows)).toEqual({ copied: 5, listed: 5, missing: 0, both: 0, extra: 0 });
    expect(rows.every((r) => r.problems.length === 0)).toBe(true);
    const halfCent = rows.find((r) => r.key === 'ORD-H3')!;
    expect([halfCent.legacy?.order.discountCents, halfCent.legacy?.paid]).toEqual([1000.5, 9004.5]);
    expect([halfCent.modern?.order.discountCents, halfCent.modern?.captured]).toEqual([1001, 9004]);
    expect(rows.find((r) => r.key === 'ord-d3')?.listed?.reason).toBe('order ID is not in the current format');
  });

  it('shows dirty rows dropped without a trace as missing, each with its finding', () => {
    const rows = migrationRows(zero('cutover-silent-drop'));
    expect(migrationCounts(rows).missing).toBe(5);
    expect(rows.filter((r) => r.outcome === 'missing').every((r) => r.problems[0]?.rule === 'EXCEPTION_MISSING')).toBe(true);
  });

  it('attaches a wrong migrated value to its row', () => {
    const truncated = migrationRows(zero('cutover-truncate-cents')).find((r) => r.key === 'ORD-H3')!;
    expect(truncated.problems.map((v) => v.rule)).toEqual(['ORDER_STATE', 'CAPTURE_AMOUNT']);
    const garbled = migrationRows(zero('cutover-garbled-name')).find((r) => r.key === 'ORD-H5')!;
    expect(garbled.problems.map((v) => [v.field, v.expected])).toEqual([['customerName', '王芳']]);
  });
});
