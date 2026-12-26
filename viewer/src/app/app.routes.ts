import { Routes } from '@angular/router';
import { Issues } from './pages/issues';
import { Overview } from './pages/overview';
import { RunList } from './pages/run-list';
import { StepInspector } from './pages/step';
import { reportResolver } from './run-store';

// Hash URLs, such as #/runs/checkout-mispost/steps/REQ-2?issue=..., so any static host works.
// The parent route loads the report once; its three pages receive it as the `report` input.
export const routes: Routes = [
  { path: '', component: RunList, title: 'Shadow · runs' },
  {
    path: 'runs/:run',
    resolve: { report: reportResolver },
    children: [
      { path: '', component: Overview, title: 'Shadow · overview' },
      { path: 'issues', component: Issues, title: 'Shadow · issues' },
      { path: 'steps', component: StepInspector, title: 'Shadow · steps' },
      { path: 'steps/:request', component: StepInspector, title: 'Shadow · step' },
    ],
  },
  { path: '**', redirectTo: '' },
];
