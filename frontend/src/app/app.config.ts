import {
  ApplicationConfig,
  ErrorHandler,
  LOCALE_ID,
  inject,
  provideBrowserGlobalErrorListeners,
  provideZonelessChangeDetection,
  provideAppInitializer,
} from '@angular/core';
import {
  provideRouter,
  TitleStrategy,
  withComponentInputBinding,
  withInMemoryScrolling,
  withNavigationErrorHandler,
  withViewTransitions,
} from '@angular/router';
import { BrandedTitleStrategy, loadBranding } from './core/branding';
import { registerLocaleData } from '@angular/common';
import localePt from '@angular/common/locales/pt-PT';
import {
  provideHttpClient,
  withInterceptors,
  withNoXsrfProtection,
  withXhr,
} from '@angular/common/http';
import { routes } from './app.routes';
import { Auth, apiInterceptor } from './core/auth';
import { httpReadTimeoutInterceptor } from './core/http-timeout';
import { PublicErrorHandler } from './core/public-error-handler';
import { isPublicPageRoute } from './core/public-route';
import { updateProtectionInterceptor } from './core/app-update';

// Numbers, currency and dates in Portuguese format everywhere (1 234,50 €, 89,7 %).
registerLocaleData(localePt);

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    { provide: ErrorHandler, useClass: PublicErrorHandler },
    { provide: LOCALE_ID, useValue: 'pt-PT' },
    provideZonelessChangeDetection(),
    provideRouter(
      routes,
      withComponentInputBinding(),
      withInMemoryScrolling({ anchorScrolling: 'enabled', scrollPositionRestoration: 'enabled' }),
      withViewTransitions({
        skipInitialTransition: true,
        onViewTransitionCreated: ({ transition, from, to }) => {
          if (
            !window.matchMedia('(display-mode: standalone)').matches ||
            window.matchMedia('(prefers-reduced-motion: reduce)').matches ||
            isPublicPageRoute(
              '/' + from.root.firstChild?.url.map((segment) => segment.path).join('/'),
            ) ||
            isPublicPageRoute(
              '/' + to.root.firstChild?.url.map((segment) => segment.path).join('/'),
            )
          )
            transition.skipTransition();
        },
      }),
      withNavigationErrorHandler((event) => inject(ErrorHandler).handleError(event.error)),
    ),
    { provide: TitleStrategy, useClass: BrandedTitleStrategy },
    provideAppInitializer(loadBranding),
    provideAppInitializer(() => {
      inject(Auth);
    }),
    provideHttpClient(
      withXhr(),
      withNoXsrfProtection(),
      withInterceptors([updateProtectionInterceptor, apiInterceptor, httpReadTimeoutInterceptor]),
    ),
  ],
};
