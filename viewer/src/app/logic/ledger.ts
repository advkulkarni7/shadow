import { Capture, LedgerState, Order, Step } from '../report';

/** Whether each side's row changed since that side's ledger after the previous step. */
export interface Changed {
  legacy: boolean;
  modern: boolean;
}

export interface OrderRow {
  key: string;
  legacy?: Order;
  modern?: Order;
  /** True when the two sides disagree on this order. */
  differs: boolean;
  /** The fields that disagree, or ['row'] when only one side has the order. */
  fields: string[];
  changed: Changed;
}

export interface CaptureRow {
  key: string;
  legacy: Capture[];
  modern: Capture[];
  differs: boolean;
  changed: Changed;
}

export interface Ledgers {
  orders: OrderRow[];
  captures: CaptureRow[];
}

const ORDER_FIELDS = ['customerId', 'paymentReference', 'tier', 'subtotalCents', 'discountCents'] as const;
const EMPTY: LedgerState = { orders: [], captures: [], exceptions: [], totalCents: 0 };

const byText = (a: string, b: string) => (a < b ? -1 : a > b ? 1 : 0);

export function differentFields(legacy?: Order, modern?: Order): string[] {
  if (!legacy || !modern) return ['row'];
  return ORDER_FIELDS.filter((field) => legacy[field] !== modern[field]);
}

/** A payment's captures as one comparable text, so duplicates and order don't hide differences. */
function captureText(captures: Capture[]): string {
  return captures
    .map((c) => `${c.orderId}:${c.cents}`)
    .sort(byText)
    .join('|');
}

function capturesOf(state: LedgerState, paymentId: string): Capture[] {
  return state.captures.filter((c) => c.paymentId === paymentId);
}

/**
 * Lines up both ledgers by business key: orders by order ID, captures by payment ID. Physical
 * keys never matter. `previous` is the step before, so each side's row can be marked as changed
 * at this step; for the first step the ledgers before were empty.
 */
export function compareLedgers(step: Step, previous?: Step): Ledgers {
  const now = { legacy: step.legacy.state, modern: step.modern.state };
  const before = { legacy: previous?.legacy.state ?? EMPTY, modern: previous?.modern.state ?? EMPTY };

  const orderKeys = [...new Set([...now.legacy.orders, ...now.modern.orders].map((o) => o.orderId))].sort(byText);
  const order = (state: LedgerState, key: string) => state.orders.find((o) => o.orderId === key);
  const orders = orderKeys.map((key): OrderRow => {
    const legacy = order(now.legacy, key);
    const modern = order(now.modern, key);
    const fields = differentFields(legacy, modern);
    return {
      key,
      legacy,
      modern,
      differs: fields.length > 0,
      fields,
      changed: {
        legacy: JSON.stringify(legacy) !== JSON.stringify(order(before.legacy, key)),
        modern: JSON.stringify(modern) !== JSON.stringify(order(before.modern, key)),
      },
    };
  });

  const paymentKeys = [...new Set([...now.legacy.captures, ...now.modern.captures].map((c) => c.paymentId))].sort(byText);
  const captures = paymentKeys.map((key): CaptureRow => {
    const legacy = capturesOf(now.legacy, key);
    const modern = capturesOf(now.modern, key);
    return {
      key,
      legacy,
      modern,
      differs: captureText(legacy) !== captureText(modern),
      changed: {
        legacy: captureText(legacy) !== captureText(capturesOf(before.legacy, key)),
        modern: captureText(modern) !== captureText(capturesOf(before.modern, key)),
      },
    };
  });

  return { orders, captures };
}

/** By default only rows that differ between the sides or changed at this step are shown. */
export function visibleRows<T extends { differs: boolean; changed: Changed }>(rows: T[], showAll: boolean): T[] {
  return showAll ? rows : rows.filter((r) => r.differs || r.changed.legacy || r.changed.modern);
}
