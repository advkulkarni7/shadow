import { ApplicationConfig, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideRouter, withComponentInputBinding, withHashLocation, withRouterConfig } from '@angular/router';
import { routes } from './app.routes';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(
      routes,
      // URLs live after the #, so the viewer needs no server-side routing.
      withHashLocation(),
      // Route parameters, query parameters and resolved data arrive as component inputs.
      withComponentInputBinding(),
      // Child pages also see the parent's :run parameter.
      withRouterConfig({ paramsInheritanceStrategy: 'always' }),
    ),
  ],
};
