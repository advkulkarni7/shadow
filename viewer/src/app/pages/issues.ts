import { Component, computed, inject, input } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { classLabel } from '../badge';
import { IssueFilter, filterIssues, rulesIn } from '../logic/issues';
import { Report, STEP_CLASSES, Side, StepClass } from '../report';

type FilterParam = 'side' | 'rule' | 'stepClass' | 'q';

/**
 * Screen 2: issues grouped as defects, with filters by side, rule and step class and a search
 * by order or payment ID. The filters live in the URL, so they survive opening an issue and
 * coming back. Selecting an issue opens its first step.
 */
@Component({
  selector: 'app-issues',
  imports: [RouterLink],
  templateUrl: './issues.html',
})
export class Issues {
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  readonly report = input.required<Report>();
  readonly run = input.required<string>();
  // Query parameters, bound by the router.
  readonly side = input<string>();
  readonly rule = input<string>();
  readonly stepClass = input<string>();
  readonly q = input<string>();

  protected readonly sides: Side[] = ['Legacy', 'Modern'];
  protected readonly stepClasses = STEP_CLASSES;
  protected readonly classLabel = classLabel;
  protected readonly rules = computed(() => rulesIn(this.report()));

  protected readonly filter = computed<IssueFilter>(() => ({
    side: this.sides.find((s) => s === this.side()) ?? '',
    rule: this.rule() ?? '',
    classification: STEP_CLASSES.find((c) => c === this.stepClass()) ?? ('' as StepClass | ''),
    search: this.q() ?? '',
  }));
  protected readonly views = computed(() => filterIssues(this.report(), this.filter()));
  protected readonly shown = computed(() => this.views().reduce((n, v) => n + v.issues.length, 0));

  protected setFilter(name: FilterParam, value: string): void {
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { [name]: value || null },
      queryParamsHandling: 'merge',
      replaceUrl: true,
    });
  }
}
