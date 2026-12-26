import { Component, computed, input } from '@angular/core';
import { diffChars } from './logic/diff';

/**
 * A name as it should be and as it was found, with exactly the characters that changed marked:
 * removed ones struck through, added ones underlined. A changed space shows as a middle dot, and
 * the words "removed" and "added" are there for screen readers, so colour is never the only signal.
 */
@Component({
  selector: 'app-name-diff',
  template: `
    <span class="name-diff">
      <span class="name-line"><span class="name-label">should be</span>&ngsp;<span class="name">
        @for (part of parts(); track $index) {
          @if (part.change === 'same') { <span>{{ part.text }}</span> }
          @else if (part.change === 'removed') { <del class="diff-removed"><span class="sr-only">removed </span>{{ visible(part.text) }}</del> }
        }
      </span></span>
      <span class="name-line"><span class="name-label">found</span>&ngsp;<span class="name">
        @for (part of parts(); track $index) {
          @if (part.change === 'same') { <span>{{ part.text }}</span> }
          @else if (part.change === 'added') { <ins class="diff-added"><span class="sr-only">added </span>{{ visible(part.text) }}</ins> }
        }
      </span></span>
    </span>
  `,
})
export class NameDiff {
  readonly expected = input.required<string>();
  readonly actual = input.required<string>();
  protected readonly parts = computed(() => diffChars(this.expected(), this.actual()));

  /** A changed space would be invisible, so it shows as a middle dot. */
  protected visible(text: string): string {
    return text.replace(/ /g, '·');
  }
}
