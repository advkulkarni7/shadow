import { Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import {
  NavigationCancel,
  NavigationEnd,
  NavigationError,
  NavigationStart,
  Router,
  RouterLink,
  RouterLinkActive,
  RouterOutlet,
} from '@angular/router';
import { runId } from './report';
import { RunStore } from './run-store';

/** The page frame: a run picker, the open run's three pages, and a loading notice while a report downloads. */
@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  templateUrl: './app.html',
})
export class App {
  private readonly router = inject(Router);
  protected readonly store = inject(RunStore);
  /** The run in the current URL, if any. */
  protected readonly run = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly id = runId;

  constructor() {
    this.store.loadList();
    this.router.events.pipe(takeUntilDestroyed()).subscribe((event) => {
      if (event instanceof NavigationStart) this.loading.set(true);
      if (event instanceof NavigationEnd || event instanceof NavigationCancel || event instanceof NavigationError) {
        this.loading.set(false);
        this.run.set(/^\/runs\/([^/?]+)/.exec(this.router.url)?.[1] ?? null);
      }
    });
  }

  protected pick(id: string): void {
    if (id) void this.router.navigate(['/runs', id]);
  }

  protected skipToContent(): void {
    document.getElementById('main')?.focus();
  }
}
