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
  withRouterConfig,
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
import { ACCESS_DENIED_NOTIFIER, Auth, apiInterceptor } from './core/auth';
import { httpReadTimeoutInterceptor } from './core/http-timeout';
import { PublicErrorHandler } from './core/public-error-handler';
import { isPublicPageRoute } from './core/public-route';
import { updateProtectionInterceptor } from './core/app-update';
import { ToastService } from './shared/ui/toast';

// Numbers, currency and dates in Portuguese format everywhere (1 234,50 €, 89,7 %).
registerLocaleData(localePt);

// A Back press cancelled by an unsaved-changes guard must restore the history index too;
// the default 'replace' leaves the user one entry back, so a second Back does nothing.
export const keepHistoryWhenNavigationIsCancelled = withRouterConfig({
  canceledNavigationResolution: 'computed',
});

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    { provide: ErrorHandler, useClass: PublicErrorHandler },
    { provide: LOCALE_ID, useValue: 'pt-PT' },
    provideZonelessChangeDetection(),
    provideRouter(
      routes,
      withComponentInputBinding(),
      keepHistoryWhenNavigationIsCancelled,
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
    {
      provide: ACCESS_DENIED_NOTIFIER,
      useFactory: () => {
        const toast = inject(ToastService);
        return (notice: { message: string; actionLabel: string; action: () => void }) => {
          toast.show(notice.message, {
            tone: 'warning',
            actionLabel: notice.actionLabel,
            action: notice.action,
          });
        };
      },
    },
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
