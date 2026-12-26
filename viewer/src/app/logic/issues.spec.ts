import { recorded } from '../../testing/reports';
import {
  NO_FILTER,
  classesByIssue,
  filterIssues,
  newCounts,
  nextNewStep,
  previousNewStep,
  rulesIn,
  stepIndex,
  stepsInClass,
} from './issues';

const mispost = recorded['checkout-mispost'];
const missingField = recorded['checkout-missing-field'];

describe('filterIssues', () => {
  it('keeps the groups as the headline, each with its issues', () => {
    const views = filterIssues(mispost, NO_FILTER);
    expect(views.map((v) => v.group.id)).toEqual(['Modern|CAPTURE_OWNER|orderId', 'Modern|UNEXPECTED_CHANGE|Captures']);
    expect(views[0].issues.map((i) => i.key)).toEqual(['PAY-B']);
  });

  it('filters by side and rule', () => {
    expect(filterIssues(mispost, { ...NO_FILTER, side: 'Legacy' })).toEqual([]);
    expect(filterIssues(mispost, { ...NO_FILTER, rule: 'CAPTURE_OWNER' }).map((v) => v.group.rule)).toEqual(['CAPTURE_OWNER']);
  });

  it('searches order and payment IDs, ignoring case', () => {
    expect(filterIssues(mispost, { ...NO_FILTER, search: 'pay-b' }).map((v) => v.group.rule)).toEqual(['CAPTURE_OWNER']);
    // ORD-A is the wrong owner of PAY-B and the key of the unexpected insert.
    expect(filterIssues(mispost, { ...NO_FILTER, search: 'ORD-A' }).length).toBe(2);
  });

  it('narrows a group to the matching issues without changing the group', () => {
    const [view] = filterIssues(missingField, { ...NO_FILTER, search: 'ORD-B' });
    expect(view.group.issueCount).toBe(2);
    expect(view.issues.map((i) => i.key)).toEqual(['ORD-B']);
  });

  it('filters by the class of the steps an issue appears in', () => {
    expect(filterIssues(mispost, { ...NO_FILTER, classification: 'MigrationRegression' }).length).toBe(2);
    expect(filterIssues(mispost, { ...NO_FILTER, classification: 'Passed' })).toEqual([]);
    expect([...classesByIssue(mispost).get('Modern|CAPTURE_OWNER|PAY-B|orderId')!]).toEqual(['MigrationRegression']);
  });

  it('lists the rules that occur', () => {
    expect(rulesIn(mispost)).toEqual(['CAPTURE_OWNER', 'UNEXPECTED_CHANGE']);
    expect(rulesIn(recorded['checkout-clean'])).toEqual([]);
  });
});

describe('New issues and step navigation', () => {
  it('counts New occurrences and the steps that have them', () => {
    expect(newCounts(mispost)).toEqual({ occurrences: 2, steps: 1 });
    expect(newCounts(recorded['checkout-clean'])).toEqual({ occurrences: 0, steps: 0 });
  });

  it('jumps to the next and previous step with a New issue', () => {
    expect(nextNewStep(mispost, 0)).toBe(1);
    expect(nextNewStep(mispost, 1)).toBeUndefined();
    expect(previousNewStep(mispost, 2)).toBe(1);
    expect(previousNewStep(mispost, 1)).toBeUndefined();
  });

  it('treats a bad receipt on a retry as New, because receipt rules are events', () => {
    // REQ-3 retries ORD-B, whose receipt again lacks customerId.
    expect(nextNewStep(missingField, 1)).toBe(2);
  });

  it('finds steps by request ID and by class', () => {
    expect(stepIndex(mispost, 'REQ-2')).toBe(1);
    expect(stepIndex(mispost, 'REQ-9')).toBe(-1);
    expect(stepsInClass(mispost, 'MigrationRegression')).toEqual([1, 2]);
    expect(stepsInClass(mispost, '')).toEqual([0, 1, 2]);
  });
});
