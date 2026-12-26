import { Component, computed, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Entry } from '../entry';
import { StripSide, moneyNote, strip, stripScale } from '../logic/chart';
import { newCounts } from '../logic/issues';
import { centsApart, dollars, ordersOff, signedDollars } from '../logic/money';
import { Cell, defectName, explain, headline, keyCount, stepName } from '../logic/story';
import { Allocation, Report, STEP_CLASSES, StepClass, firstFingerprint } from '../report';

const STEP_WORDS: Record<StepClass, [string, string]> = {
  Passed: ['passed', 'passed'],
  MigrationRegression: ['migration regression', 'migration regressions'],
  LegacyDefectFixed: ['fixed legacy defect', 'fixed legacy defects'],
  SharedViolation: ['shared violation', 'shared violations'],
  NeedsReview: ['needs review', 'need review'],
  Inconclusive: ['inconclusive', 'inconclusive'],
};

/** Screen 1: the verdict in one sentence, then the findings in plain words, then where the money sits. */
@Component({
  selector: 'app-overview',
  imports: [RouterLink, Entry],
  templateUrl: './overview.html',
})
export class Overview {
  readonly report = input.required<Report>();
  readonly run = input.required<string>();

  protected readonly head = computed(() => headline(this.report()));
  protected readonly counts = computed(() => newCounts(this.report()));

  /** Each issue group as a finding: a plain name, how many keys it hit, and one example. */
  protected readonly findings = computed(() => {
    const summary = this.report().summary;
    return summary.groups.map((group) => {
      const first = summary.issues.find((i) => i.group === group.id);
      return {
        group,
        name: defectName(group, first),
        count: keyCount(group.rule, group.issueCount),
        example: first ? explain(first) : group.example,
        fingerprint: firstFingerprint(group),
      };
    });
  });

  protected readonly steps = computed(() =>
    STEP_CLASSES.filter((c) => this.report().summary.stepsByClassification[c] > 0).map((c) => {
      const count = this.report().summary.stepsByClassification[c];
      return { name: c, text: `${count} ${STEP_WORDS[c][count === 1 ? 0 : 1]}` };
    }),
  );

  protected readonly cents = computed(() => this.report().summary.centsByOrder);
  /** The runner's own sums, in exact decimals: nothing here adds money up. */
  protected readonly totals = computed(() => this.report().summary.centsTotals);
  /** Whether legacy is expected to hold some orders differently from modern, after a cutover. */
  protected readonly legacyDiffers = computed(() => this.cents().some((r) => r.legacyExpected !== r.modernExpected));
  protected readonly off = computed(() => ordersOff(this.cents()));
  /** Large runs list only the orders that are off, unless asked for all of them. */
  protected readonly showAllOrders = signal(false);
  protected readonly rows = computed(() =>
    this.showAllOrders() || this.off().length === 0 ? this.cents() : this.off(),
  );

  /**
   * The money as one bar per side, cut into a slice per order: what modern should hold, then what
   * each side holds. Legacy appears only when it is off what it should hold itself.
   */
  protected readonly strips = computed(() => {
    const rows = this.cents();
    const sum = this.totals();
    const scale = stripScale(sum);
    const sides: [string, StripSide][] = [['Expected', 'modernExpected']];
    if (rows.some((r) => r.legacy !== r.legacyExpected)) sides.push(['Legacy', 'legacy']);
    sides.push(['Modern', 'modern']);
    const cell = (held: number, expected: number): Cell =>
      ({ text: dollars(held), state: held === expected ? 'ok' : 'wrong', expected: dollars(expected) });
    return sides.map(([name, side]) => ({
      name,
      side,
      slices: strip(rows, side, scale),
      total: side === 'modernExpected' ? null
        : side === 'legacy' ? cell(sum.legacy, sum.legacyExpected) : cell(sum.modern, sum.modernExpected),
    }));
  });
  protected readonly note = computed(() => moneyNote(this.cents()));

  protected readonly dollars = dollars;
  protected readonly stepName = stepName;

  /** What a side should hold on an order: each side has its own expectation. */
  protected expectedFor(row: Allocation, side: 'legacy' | 'modern'): number {
    return side === 'legacy' ? row.legacyExpected : row.modernExpected;
  }

  /** How far a side is from what it should hold, in words. */
  protected offBy(row: Allocation, side: 'legacy' | 'modern'): string {
    const difference = centsApart(row[side], this.expectedFor(row, side));
    return difference === 0 ? '' : `${signedDollars(difference)} ${difference > 0 ? 'over' : 'under'}`;
  }

  /** A slice is drawn slightly narrower than its share, so neighbouring orders stay apart. */
  protected sliceWidth(width: number): number {
    return width > 3 ? width - 1.5 : width;
  }
}
