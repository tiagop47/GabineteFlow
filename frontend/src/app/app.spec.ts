import { ChangeDetectionStrategy, Component, ErrorHandler } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { onTestFinished } from 'vitest';
import { App } from './app';
import { Auth, Session } from './core/auth';
import { InternalCrashState, PublicErrorHandler } from './core/public-error-handler';

@Component({
  template: '<label>Nota <textarea></textarea></label>',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
class DraftPage {}

@Component({
  template: '<p>Entrar</p>',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
class LoginStub {}

it('oferece recuperação numa rota interna fora do shell e conserva o ecrã enquanto espera', async () => {
  stubDialog();
  vi.spyOn(console, 'error').mockImplementation(() => undefined);
  TestBed.configureTestingModule({
    imports: [App],
    providers: [
      provideRouter([{ path: 'conta', component: DraftPage }]),
      { provide: ErrorHandler, useClass: PublicErrorHandler },
    ],
  });
  const fixture = TestBed.createComponent(App);
  fixture.detectChanges();
  const router = TestBed.inject(Router);
  await router.navigateByUrl('/conta');
  fixture.detectChanges();
  const page: HTMLElement = fixture.nativeElement;
  const draft = page.querySelector('textarea')!;
  draft.value = 'Rascunho fictício';

  TestBed.inject(ErrorHandler).handleError(new Error('Falha alheia ao formulário'));
  fixture.detectChanges();

  const dialog = page.querySelector('dialog')!;
  const buttons = Array.from(dialog.querySelectorAll('button'));
  expect(dialog.open).toBe(true);
  expect(dialog.textContent).toContain(TestBed.inject(InternalCrashState).reference());
  expect(draft.closest('[inert]')).not.toBeNull();
  expect(page.querySelector('textarea')).toBe(draft);
  expect(draft.value).toBe('Rascunho fictício');
  expect(buttons.some((button) => button.textContent?.trim() === 'Recarregar página')).toBe(true);
  expect(dialog.querySelector('a[href="/hoje"]')?.textContent?.trim()).toBe('Voltar ao início');
  expect(router.url).toBe('/conta');
  vi.restoreAllMocks();
});

function stubDialog(): void {
  const prototype = HTMLDialogElement.prototype;
  const methods = Object.getOwnPropertyDescriptors(prototype);
  Object.defineProperties(prototype, {
    showModal: {
      configurable: true,
      value(this: HTMLDialogElement) {
        this.open = true;
      },
    },
    close: {
      configurable: true,
      value(this: HTMLDialogElement) {
        this.open = false;
      },
    },
  });
  onTestFinished(() => {
    for (const name of ['showModal', 'close']) {
      if (methods[name]) Object.defineProperty(prototype, name, methods[name]);
      else Reflect.deleteProperty(prototype, name);
    }
  });
}

it('conserva o formulário montado após a expiração e a reautenticação', async () => {
  stubDialog();
  const reauthenticate = vi.fn(() => {
    TestBed.inject(Session).reauthenticationRequired.set(false);
    return Promise.resolve();
  });
  TestBed.configureTestingModule({
    imports: [App],
    providers: [
      provideRouter([{ path: 'draft', component: DraftPage }]),
      { provide: Auth, useValue: { reauthenticate } },
    ],
  });
  const session = TestBed.inject(Session);
  session.user.set({
    id: 'user',
    name: 'operador',
    roles: ['Admin'],
    clinicId: 'clinic',
    clinicName: 'Gabinete',
    timeZone: 'Europe/Lisbon',
  });
  const fixture = TestBed.createComponent(App);
  fixture.detectChanges();
  const router = TestBed.inject(Router);
  await router.navigateByUrl('/draft');
  fixture.detectChanges();
  const element: HTMLElement = fixture.nativeElement;
  const draft = element.querySelector('textarea')!;
  draft.value = 'Rascunho clínico fictício';

  session.reauthenticationRequired.set(true);
  fixture.detectChanges();
  const dialog = element.querySelector('dialog')!;
  expect(dialog.open).toBe(true);
  expect(dialog.querySelector('[aria-label="Fechar"]')).toBeNull();
  expect(element.querySelector('textarea')).toBe(draft);
  expect(router.url).toBe('/draft');

  const input = dialog.querySelector('input')!;
  input.value = 'palavra-passe-fictícia';
  input.dispatchEvent(new Event('input'));
  dialog.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
  await fixture.whenStable();
  fixture.detectChanges();

  expect(reauthenticate).toHaveBeenCalledWith('palavra-passe-fictícia');
  expect(element.querySelector('dialog')).toBeNull();
  expect(element.querySelector('textarea')).toBe(draft);
  expect(draft.value).toBe('Rascunho clínico fictício');
});

it('permite terminar sessão e descartar alterações a partir do diálogo de reautenticação', async () => {
  stubDialog();
  const endServerSession = vi.fn(() => Promise.reject(new Error('401')));
  const clearContext = vi.fn(() => {
    const session = TestBed.inject(Session);
    session.reauthenticationRequired.set(false);
    session.user.set(null);
  });
  TestBed.configureTestingModule({
    imports: [App],
    providers: [
      provideRouter([
        { path: 'draft', component: DraftPage },
        { path: 'entrar', component: LoginStub },
      ]),
      { provide: Auth, useValue: { endServerSession, clearContext } },
    ],
  });
  const session = TestBed.inject(Session);
  session.user.set({
    id: 'user',
    name: 'operador',
    roles: ['Admin'],
    clinicId: 'clinic',
    clinicName: 'Gabinete',
    timeZone: 'Europe/Lisbon',
  });
  const fixture = TestBed.createComponent(App);
  fixture.detectChanges();
  const router = TestBed.inject(Router);
  await router.navigateByUrl('/draft');
  fixture.detectChanges();

  session.reauthenticationRequired.set(true);
  fixture.detectChanges();
  const element: HTMLElement = fixture.nativeElement;
  const signOutButton = Array.from(
    element.querySelectorAll<HTMLButtonElement>('dialog button[type="button"]'),
  ).find((button) => button.textContent?.includes('Terminar sessão'))!;
  expect(signOutButton).toBeTruthy();

  signOutButton.click();
  await fixture.whenStable();
  fixture.detectChanges();

  expect(endServerSession).toHaveBeenCalledOnce();
  expect(clearContext).toHaveBeenCalledOnce();
  expect(element.querySelector('dialog')).toBeNull();
  expect(router.url).toBe('/entrar');
});
