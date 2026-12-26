import { Component, computed, inject, input, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Entry } from '../entry';
import { NameDiff } from '../name-diff';
import { newViolations, nextNewStep, previousNewStep, stepIndex, stepsInClass, violationsOf } from '../logic/issues';
import { compareLedgers, visibleRows } from '../logic/ledger';
import { MigrationRow, migrationCounts, migrationRows } from '../logic/migration';
import { dollars } from '../logic/money';
import { compareReceipts, isObject, jsonText } from '../logic/receipts';
import {
  EXPECTED_REPLY, FAULT_NAMES, KIND_NAMES, classLabel, classMeaning, explain, paymentView, replyView, stepHeadline,
} from '../logic/story';
import { Capture, MIGRATION, Observation, Order, Report, STEP_CLASSES, Side, Step, StepClass, Verdict, Violation } from '../report';

interface SideView {
  name: 'Legacy' | 'Modern';
  seen: Observation;
  missingRows: string[];
}

const OPERATIONS: Record<string, string> = { I: 'insert', U: 'update', D: 'delete' };
const MARKS: Record<Verdict, string> = { Passed: '✓', Blocked: '✗', Inconclusive: '?' };

/**
 * Screen 3: one step. It opens with what went wrong in one line and what each side's receipt says
 * next to what its database holds; the request, full replies, ledgers and changed keys are folded
 * below. Built for sample-100: the step list can be filtered by class, "next new finding" skips
 * steps that only repeat earlier problems, and the ledgers show only rows that differ between the
 * sides or changed at this step unless the full ledger is asked for.
 */
@Component({
  selector: 'app-step',
  imports: [RouterLink, Entry, NameDiff],
  templateUrl: './step.html',
})
export class StepInspector {
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  readonly report = input.required<Report>();
  readonly run = input.required<string>();
  /** The request ID in the URL. Without one, the first step in the list opens. */
  readonly request = input<string>();
  /** The fingerprint of an issue to highlight, from the query string. */
  readonly issue = input<string>();
  /** The step class the list is filtered by, from the query string. */
  readonly stepClass = input<string>();

  protected readonly showFullLedger = signal(false);

  protected readonly classFilter = computed<StepClass | ''>(() => STEP_CLASSES.find((c) => c === this.stepClass()) ?? '');
  protected readonly classOptions = computed(() =>
    STEP_CLASSES.map((name) => ({ name, label: classLabel(name), count: this.report().summary.stepsByClassification[name] }))
      .filter((c) => c.count > 0),
  );
  protected readonly list = computed(() => stepsInClass(this.report(), this.classFilter()));
  protected readonly index = computed(() => {
    const requested = this.request();
    return requested ? stepIndex(this.report(), requested) : (this.list()[0] ?? 0);
  });
  protected readonly step = computed<Step | undefined>(() => this.report().steps[this.index()]);

  // Navigation: previous and next follow the filtered list; the New jumps cover the whole run.
  protected readonly previous = computed(() => this.list().filter((i) => i < this.index()).at(-1));
  protected readonly next = computed(() => this.list().find((i) => i > this.index()));
  protected readonly previousNew = computed(() => previousNewStep(this.report(), this.index()));
  protected readonly nextNew = computed(() => nextNewStep(this.report(), this.index()));

  protected readonly isRetry = computed(() => {
    const orderId = this.step()?.request.orderId;
    return this.report().steps.slice(0, Math.max(this.index(), 0)).some((s) => s.request.orderId === orderId);
  });
  protected readonly isLast = computed(() => this.index() === this.report().steps.length - 1);

  // With a history, step 0 is the migration and the requests count from 1.
  private readonly hasMigration = computed(() => this.report().steps[0]?.request.requestId === MIGRATION);
  protected readonly stepNumber = computed(() => this.index() + (this.hasMigration() ? 0 : 1));
  protected readonly lastStepNumber = computed(() => this.report().steps.length - (this.hasMigration() ? 1 : 0));

  protected readonly reply = computed(() => {
    const s = this.step();
    return s ? replyView(s) : [];
  });
  protected readonly migration = computed(() => {
    const s = this.step();
    return s?.check.kind === 'Migration' ? migrationRows(s) : [];
  });
  protected readonly counts = computed(() => migrationCounts(this.migration()));

  protected readonly headline = computed(() => {
    const s = this.step();
    return s ? stepHeadline(s) : '';
  });
  protected readonly payment = computed(() => {
    const s = this.step();
    return s ? paymentView(s) : [];
  });

  protected readonly sides = computed<SideView[]>(() => {
    const s = this.step();
    if (!s) return [];
    return [
      { name: 'Legacy', seen: s.legacy, missingRows: s.check.legacyMissingRows },
      { name: 'Modern', seen: s.modern, missingRows: s.check.modernMissingRows },
    ];
  });
  protected readonly receipts = computed(() => {
    const s = this.step();
    return s ? compareReceipts(s.legacy.receipt, s.modern.receipt, this.report().ignoredReceiptFields) : null;
  });

  protected readonly fresh = computed(() => {
    const s = this.step();
    return s ? newViolations(s) : [];
  });
  protected readonly persisting = computed(() => {
    const s = this.step();
    return s ? violationsOf(s).filter((v) => v.persistence === 'Persisting') : [];
  });
  protected readonly followingPersisting = computed(() => this.persisting().some((v) => v.fingerprint === this.issue()));

  /** The business key of the highlighted issue: the third part of its fingerprint. */
  protected readonly focusKey = computed(() => this.issue()?.split('|')[2]);

  protected readonly ledgers = computed(() => {
    const s = this.step();
    return s ? compareLedgers(s, this.report().steps[this.index() - 1]) : { orders: [], captures: [] };
  });
  protected readonly orders = computed(() => visibleRows(this.ledgers().orders, this.showFullLedger()));
  protected readonly captures = computed(() => visibleRows(this.ledgers().captures, this.showFullLedger()));
  protected readonly hiddenRows = computed(
    () => this.ledgers().orders.length + this.ledgers().captures.length - this.orders().length - this.captures().length,
  );

  protected readonly dollars = dollars;

  protected kindName(kind: string): string {
    return KIND_NAMES[kind] ?? kind;
  }

  protected expectedReply(kind: string): string {
    return EXPECTED_REPLY[kind] ?? '';
  }

  protected faultName(fault: string): string {
    return FAULT_NAMES[fault] ?? fault;
  }

  /** A finding about a customer name, shown with the characters that changed. */
  protected isNameFinding(v: Violation): boolean {
    return v.field === 'customerName' && v.expected !== null && v.actual !== null;
  }

  protected outcomeText(row: MigrationRow): string {
    switch (row.outcome) {
      case 'copied': return 'Copied.';
      case 'listed': return `Listed as an exception: ${row.listed!.reason}.`;
      case 'missing': return 'Missing: neither copied nor listed.';
      case 'both': return 'Copied, and listed as an exception too.';
      default: return 'Extra: legacy has no such ticket.';
    }
  }
  protected readonly isObject = isObject;
  protected readonly explain = explain;
  protected readonly classLabel = classLabel;
  protected readonly classMeaning = classMeaning;

  protected mark(verdict: Verdict): string {
    return MARKS[verdict];
  }

  /** How a side answered: its HTTP status, or that no reply arrived. */
  protected replyNote(step: Step, side: Side): string {
    const seen = side === 'Modern' ? step.modern : step.legacy;
    return seen.transportError ? 'no reply' : `HTTP ${seen.status}`;
  }

  protected requestAt(index: number): string {
    return this.report().steps[index].request.requestId;
  }

  protected newCount(step: Step): number {
    return newViolations(step).length;
  }

  protected operation(code: string): string {
    return OPERATIONS[code] ?? code;
  }

  /** An order as short parts, marking the fields that differ from the other side. */
  protected orderParts(order: Order, differing: string[]): { name: string; text: string; differs: boolean }[] {
    return [
      { name: 'customerId', text: order.customerId },
      { name: 'paymentReference', text: order.paymentReference },
      { name: 'tier', text: order.tier },
      { name: 'subtotalCents', text: dollars(order.subtotalCents) },
      { name: 'discountCents', text: `discount ${dollars(order.discountCents)}` },
    ].map((part) => ({ ...part, differs: differing.includes(part.name) }));
  }

  protected captureText(capture: Capture): string {
    return `${capture.orderId} · ${dollars(capture.cents)}`;
  }

  /** One side's receipt fields, for when the two receipts cannot be compared field by field. */
  protected receiptFields(receipt: unknown): { field: string; value: string; ignored: boolean }[] {
    if (!isObject(receipt)) return [];
    return Object.entries(receipt).map(([field, value]) => ({
      field,
      value: jsonText(value),
      ignored: this.report().ignoredReceiptFields.includes(field),
    }));
  }

  protected filterSteps(value: string): void {
    const classification = STEP_CLASSES.find((c) => c === value) ?? '';
    const list = stepsInClass(this.report(), classification);
    const target = list.includes(this.index()) ? this.index() : list[0];
    void this.router.navigate(['/runs', this.run(), 'steps', ...(target === undefined ? [] : [this.requestAt(target)])], {
      queryParams: { stepClass: classification || null },
      queryParamsHandling: 'merge',
    });
  }
}
