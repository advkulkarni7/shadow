import { lostReply, recorded } from './reports';

/** Every object key path in a value, such as "steps[].check.byOrder[].orderId". */
function paths(value: unknown, prefix = '', found = new Set<string>()): Set<string> {
  if (Array.isArray(value)) {
    for (const item of value) paths(item, `${prefix}[]`, found);
  } else if (typeof value === 'object' && value !== null) {
    for (const [key, child] of Object.entries(value)) {
      const path = prefix ? `${prefix}.${key}` : key;
      found.add(path);
      // A receipt is whatever the target sent, so its inside has no fixed shape.
      if (key !== 'receipt') paths(child, path, found);
    }
  }
  return found;
}

describe('the hand-made lost-reply report', () => {
  it('has exactly the shape of a report the runner wrote', () => {
    expect([...paths(lostReply)].sort()).toEqual([...paths(recorded['checkout-mispost'])].sort());
  });

  it('covers what none of the recorded runs has', () => {
    const [invalidBody, lost] = lostReply.steps;
    expect(invalidBody.modern.receipt).toBeNull();
    expect(invalidBody.modern.body).toContain('<html>');
    expect(lost.modern.status).toBe(0);
    expect(lost.modern.transportError).toContain('Timeout');
    expect(lost.check.receiptsMatch).toBeNull();
    expect(lost.check.modernMissingRows.length).toBe(2);
    expect(lostReply.stopped).toContain('REQ-2');

    const everyRecordedStep = Object.values(recorded).flatMap((r) => r.steps);
    expect(everyRecordedStep.some((s) => s.modern.transportError || s.legacy.transportError)).toBe(false);
    expect(Object.values(recorded).some((r) => r.stopped)).toBe(false);
  });
});
