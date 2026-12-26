import { Component, computed, inject, input } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { IssueFilter, filterIssues, rulesIn } from '../logic/issues';
import { classLabel, defectName, explain, keyCount, shown } from '../logic/story';
import { Issue, IssueGroup, Report, STEP_CLASSES, Side, StepClass } from '../report';

type FilterParam = 'side' | 'rule' | 'stepClass' | 'q';

/**
 * Screen 2: issues grouped as defects, each under its plain name with the rule ID as small print,
 * with filters by side, rule and step class and a search by order or payment ID. The filters live in the URL, so they survive opening an issue and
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
  protected readonly keyCount = keyCount;
  protected readonly explain = explain;
  protected readonly rules = computed(() => rulesIn(this.report()));

  protected readonly filter = computed<IssueFilter>(() => ({
    side: this.sides.find((s) => s === this.side()) ?? '',
    rule: this.rule() ?? '',
    classification: STEP_CLASSES.find((c) => c === this.stepClass()) ?? ('' as StepClass | ''),
    search: this.q() ?? '',
  }));
  protected readonly views = computed(() => filterIssues(this.report(), this.filter()));
  protected readonly shown = computed(() => this.views().reduce((n, v) => n + v.issues.length, 0));

  /** A defect's plain name, worded from its first issue in the run. */
  protected name(group: IssueGroup): string {
    return defectName(group, this.report().summary.issues.find((i) => i.group === group.id));
  }

  /** An expected or actual value as people read it: amounts in dollars, a missing value as "(absent)". */
  protected value(issue: Issue, value: string | null): string {
    return value === null ? '(absent)' : shown(issue.field, value);
  }

  protected setFilter(name: FilterParam, value: string): void {
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { [name]: value || null },
      queryParamsHandling: 'merge',
      replaceUrl: true,
    });
  }
}
