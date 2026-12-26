import { Component, input } from '@angular/core';
import { Cell } from './logic/story';

/**
 * One value marked the way an auditor marks a ledger: a reconciled value gets a tick, a wrong
 * value is struck through with what it should be beside it, and an unknown value is set in
 * italics. The words are there for screen readers, so the colour is never the only signal.
 */
@Component({
  selector: 'app-entry',
  template: `
    @let c = cell();
    @switch (c.state) {
      @case ('ok') {
        <span class="figure">{{ c.text }}</span>&ngsp;<span class="tick" role="img" aria-label="reconciled">✓</span>
      }
      @case ('wrong') {
        @if (c.expected !== undefined) {
          <del><span class="sr-only">recorded </span>{{ c.text }}</del>&ngsp;<ins><span class="should">should be </span>{{ c.expected }}</ins>
        } @else {
          <span class="wrong"><span class="cross" aria-hidden="true">✗</span> {{ c.text }}</span>
        }
      }
      @default {
        <span class="unknown">{{ c.text }}</span>
      }
    }
  `,
})
export class Entry {
  readonly cell = input.required<Cell>();
}
