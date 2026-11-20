import { bootstrapApplication } from '@angular/platform-browser';
import { appConfig } from './app/app.config';
import { App } from './app/app';
import { isPublicPageRoute } from './app/core/public-route';
import { registerServiceWorker, startInstallPrompt } from './app/core/pwa';

// The staff app is installable; the anonymous clinic pages are not.
const publicPage = isPublicPageRoute(window.location.pathname);
if (!publicPage) startInstallPrompt();
bootstrapApplication(App, appConfig).catch(() => {
  document.body.textContent = 'Não foi possível iniciar a aplicação. Atualize a página.';
});
if (!publicPage) registerServiceWorker();
