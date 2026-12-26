import { Component, computed, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Badge } from '../badge';
import { newCounts } from '../logic/issues';
import { allocationStory, dollars, ordersOff, signedDollars, totals } from '../logic/money';
import { Allocation, Report, STEP_CLASSES, firstFingerprint } from '../report';

const VERDICTS: Record<string, string> = {
  Passed: 'Both sides satisfied the contract and matched at every step.',
  Blocked: 'At least one step is a migration regression, a shared violation or needs review.',
  Inconclusive: 'Nothing blocks, but evidence is missing for at least one step, so the run cannot pass.',
};

/** Screen 1: a run's verdict, its issue groups first, then the cents by order. */
@Component({
  selector: 'app-overview',
  imports: [RouterLink, Badge],
  templateUrl: './overview.html',
})
export class Overview {
  readonly report = input.required<Report>();
  readonly run = input.required<string>();

  protected readonly verdictText = computed(() => VERDICTS[this.report().verdict]);
  protected readonly counts = computed(() => newCounts(this.report()));
  protected readonly classes = computed(() =>
    STEP_CLASSES.filter((c) => this.report().summary.stepsByClassification[c] > 0).map((c) => ({
      name: c,
      count: this.report().summary.stepsByClassification[c],
    })),
  );

  protected readonly cents = computed(() => this.report().summary.centsByOrder);
  protected readonly totals = computed(() => totals(this.cents()));
  protected readonly story = computed(() => allocationStory(this.cents()));
  protected readonly off = computed(() => ordersOff(this.cents()));
  /** Large runs list only the orders that are off, unless asked for all of them. */
  protected readonly showAllOrders = signal(false);
  protected readonly rows = computed(() =>
    this.showAllOrders() || this.off().length === 0 ? this.cents() : this.off(),
  );

  protected readonly dollars = dollars;
  protected readonly firstFingerprint = firstFingerprint;

  /** How far a side is from the expected amount, in words. */
  protected offBy(row: Allocation, side: 'legacy' | 'modern'): string {
    const difference = row[side] - row.expected;
    return difference === 0 ? '' : `${signedDollars(difference)} ${difference > 0 ? 'over' : 'under'}`;
  }
}
