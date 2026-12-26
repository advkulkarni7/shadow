import { Injectable, inject, signal } from '@angular/core';
import { RedirectCommand, ResolveFn, Router } from '@angular/router';
import { Report, RunEntry, fileOf } from './report';

async function getJson<T>(url: string): Promise<T> {
  const response = await fetch(url);
  if (!response.ok) throw new Error(`Could not load ${url} (HTTP ${response.status}).`);
  return (await response.json()) as T;
}

/**
 * Loads the run list from runs/index.json once, and a report only when it is opened: together
 * the reports are about 20 MB. The last opened report is kept, so moving between its pages is
 * instant. Paths are relative, so the viewer works from any folder on a static host.
 */
@Injectable({ providedIn: 'root' })
export class RunStore {
  readonly runs = signal<RunEntry[] | null>(null);
  readonly error = signal<string | null>(null);
  private index?: Promise<RunEntry[]>;
  private opened?: { id: string; report: Promise<Report> };

  list(): Promise<RunEntry[]> {
    this.index ??= getJson<RunEntry[]>('runs/index.json').then(
      (runs) => {
        this.runs.set(runs);
        return runs;
      },
      (error: unknown) => {
        this.index = undefined;
        throw error;
      },
    );
    return this.index;
  }

  /** Starts loading the run list for display; a failure is kept in `error` for the page to show. */
  loadList(): void {
    this.list().catch((error: unknown) => this.error.set(error instanceof Error ? error.message : String(error)));
  }

  async open(id: string): Promise<Report> {
    const runs = await this.list();
    if (!runs.some((r) => r.file === fileOf(id))) throw new Error(`There is no recorded run called "${id}".`);
    if (this.opened?.id !== id) {
      const report = getJson<Report>(`runs/${fileOf(id)}`);
      this.opened = { id, report };
      report.catch(() => (this.opened = undefined));
    }
    return this.opened.report;
  }
}

/** Loads the run named in the URL before its pages open. A bad name goes back to the run list. */
export const reportResolver: ResolveFn<Report> = async (route) => {
  const store = inject(RunStore);
  const router = inject(Router);
  try {
    const report = await store.open(route.paramMap.get('run') ?? '');
    store.error.set(null);
    return report;
  } catch (error) {
    store.error.set(error instanceof Error ? error.message : String(error));
    return new RedirectCommand(router.parseUrl('/'));
  }
};
