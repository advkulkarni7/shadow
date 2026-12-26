import { Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Badge } from '../badge';
import { runId } from '../report';
import { RunStore } from '../run-store';

/** The recorded runs, built from runs/index.json alone. A report loads only when it is opened. */
@Component({
  selector: 'app-run-list',
  imports: [RouterLink, Badge],
  template: `
    <h1>Recorded runs</h1>
    <p class="lede">
      Each run replays the same ordered checkout requests against the legacy store and one modern variant,
      then compares both with each other and with the written contract.
    </p>
    @if (store.error(); as error) {
      <p class="notice bad" role="alert">{{ error }}</p>
    }
    @if (store.runs(); as runs) {
      <div class="scroll">
        <table>
          <caption>{{ runs.length }} runs</caption>
          <thead>
            <tr><th scope="col">Run</th><th scope="col">Scenario</th><th scope="col">Variant</th><th scope="col">Verdict</th></tr>
          </thead>
          <tbody>
            @for (run of runs; track run.file) {
              <tr>
                <th scope="row"><a [routerLink]="['/runs', id(run.file)]">{{ id(run.file) }}</a></th>
                <td>{{ run.scenario }}</td>
                <td>{{ run.variant }}</td>
                <td><app-badge [value]="run.verdict" /></td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    } @else if (!store.error()) {
      <p role="status">Loading the run list…</p>
    }
  `,
})
export class RunList {
  protected readonly store = inject(RunStore);
  protected readonly id = runId;
}
