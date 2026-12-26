import { Issue, IssueGroup, Report, Side, Step, StepClass, Violation } from '../report';

export interface IssueFilter {
  side: Side | '';
  rule: string;
  classification: StepClass | '';
  /** Part of an order or payment ID. */
  search: string;
}

export const NO_FILTER: IssueFilter = { side: '', rule: '', classification: '', search: '' };

export interface GroupView {
  group: IssueGroup;
  issues: Issue[];
}

export function violationsOf(step: Step): Violation[] {
  return [...step.check.legacyViolations, ...step.check.modernViolations];
}

export function newViolations(step: Step): Violation[] {
  return violationsOf(step).filter((v) => v.persistence === 'New');
}

/** The classes of the steps in which each issue appears, by fingerprint. */
export function classesByIssue(report: Report): Map<string, Set<StepClass>> {
  const classes = new Map<string, Set<StepClass>>();
  for (const step of report.steps) {
    for (const v of violationsOf(step)) {
      const set = classes.get(v.fingerprint) ?? new Set<StepClass>();
      set.add(step.check.classification);
      classes.set(v.fingerprint, set);
    }
  }
  return classes;
}

/**
 * Issue groups stay the headline. A group is kept when at least one of its issues passes the
 * filter, and lists only those issues. The classification filter keeps issues that appear in
 * at least one step of that class.
 */
export function filterIssues(report: Report, filter: IssueFilter): GroupView[] {
  const classes = classesByIssue(report);
  const term = filter.search.trim().toUpperCase();
  const keep = (issue: Issue) =>
    (!filter.side || issue.side === filter.side) &&
    (!filter.rule || issue.rule === filter.rule) &&
    (!filter.classification || (classes.get(issue.fingerprint)?.has(filter.classification) ?? false)) &&
    (!term || issue.key.toUpperCase().includes(term) || issue.orders.some((o) => o.toUpperCase().includes(term)));

  return report.summary.groups
    .map((group) => ({
      group,
      issues: report.summary.issues.filter((i) => i.group === group.id && keep(i)),
    }))
    .filter((view) => view.issues.length > 0);
}

/** The rule IDs that occur in a run, for the rule filter. */
export function rulesIn(report: Report): string[] {
  return [...new Set(report.summary.groups.map((g) => g.rule))].sort();
}

/** How many violations were New across the run, and in how many steps. */
export function newCounts(report: Report): { occurrences: number; steps: number } {
  const perStep = report.steps.map((s) => newViolations(s).length);
  return { occurrences: perStep.reduce((a, b) => a + b, 0), steps: perStep.filter((n) => n > 0).length };
}

export function stepIndex(report: Report, requestId: string): number {
  return report.steps.findIndex((s) => s.request.requestId === requestId);
}

/** The nearest step after `from` that has at least one New violation. */
export function nextNewStep(report: Report, from: number): number | undefined {
  for (let i = from + 1; i < report.steps.length; i++) if (newViolations(report.steps[i]).length) return i;
  return undefined;
}

/** The nearest step before `from` that has at least one New violation. */
export function previousNewStep(report: Report, from: number): number | undefined {
  for (let i = from - 1; i >= 0; i--) if (newViolations(report.steps[i]).length) return i;
  return undefined;
}

/** Step positions in run order, keeping only one class when one is given. */
export function stepsInClass(report: Report, classification: StepClass | ''): number[] {
  return report.steps
    .map((step, index) => ({ step, index }))
    .filter(({ step }) => !classification || step.check.classification === classification)
    .map(({ index }) => index);
}
