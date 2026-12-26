import { Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { describeRun, groupRuns, scenarioName } from '../logic/story';
import { RunEntry, runId } from '../report';
import { RunStore } from '../run-store';

/** The demo run that the page points to first. */
const START = 'sample-100-mispost';

/**
 * The recorded runs, built from runs/index.json alone; a report loads only when it is opened.
 * Each run is described in a sentence: what it demonstrates and what Shadow decided.
 */
@Component({
  selector: 'app-run-list',
  imports: [RouterLink],
  template: `
    <h1>Recorded runs</h1>
    <p class="intro">
      Each run replays the same ordered checkout requests against the legacy store and one version of its
      modern rewrite, then checks both against each other and against a written contract.
    </p>
    @if (store.error(); as error) {
      <p class="notice bad" role="alert">{{ error }}</p>
    }
    @if (store.runs(); as runs) {
      @if (hasStart()) {
        <p class="start">
          <a [routerLink]="['/runs', start]">Start here: 100 orders whose receipts and totals match, while the money sits on the wrong orders →</a>
        </p>
      }
      @for (group of groups(); track group.scenario) {
        <section class="group" [attr.aria-labelledby]="'scenario-' + group.scenario">
          <h2 [id]="'scenario-' + group.scenario">{{ name(group.scenario) }} <small>{{ group.scenario }}</small></h2>
          <ul class="runs">
            @for (run of group.runs; track run.file) {
              @let about = describe(run);
              <li>
                <div>
                  <a class="run-title" [routerLink]="['/runs', id(run.file)]">{{ about.title }}</a>
                  <p>{{ about.sentence }} <code class="aside">{{ id(run.file) }}</code></p>
                </div>
                <span class="verdict-word" [attr.data-verdict]="run.verdict">{{ run.verdict }}</span>
              </li>
            }
          </ul>
        </section>
      }
    } @else if (!store.error()) {
      <p role="status">Loading the run list…</p>
    }
  `,
})
export class RunList {
  protected readonly store = inject(RunStore);
  protected readonly id = runId;
  protected readonly name = scenarioName;
  protected readonly describe = describeRun;
  protected readonly start = START;

  protected readonly groups = computed(() => groupRuns(this.store.runs() ?? []));
  protected readonly hasStart = computed(() => (this.store.runs() ?? []).some((r: RunEntry) => runId(r.file) === START));
}
