import { Component, computed, input } from '@angular/core';

const LABELS: Record<string, string> = {
  MigrationRegression: 'Migration regression',
  LegacyDefectFixed: 'Legacy defect fixed',
  SharedViolation: 'Shared violation',
  NeedsReview: 'Needs review',
};

/** A verdict, step class or persistence as a labelled badge. The text carries the meaning; colour only adds to it. */
@Component({
  selector: 'app-badge',
  template: `<span class="badge" [attr.data-value]="value()">{{ label() }}</span>`,
})
export class Badge {
  readonly value = input.required<string>();
  protected readonly label = computed(() => LABELS[this.value()] ?? this.value());
}

export const classLabel = (value: string) => LABELS[value] ?? value;
