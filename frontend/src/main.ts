import { bootstrapApplication } from '@angular/platform-browser';
import { appConfig } from './app/app.config';
import { App } from './app/app';
bootstrapApplication(App, appConfig).catch(() => {
  document.body.textContent = 'Não foi possível iniciar a aplicação. Atualize a página.';
});
