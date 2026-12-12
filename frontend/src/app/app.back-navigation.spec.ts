import { Location } from '@angular/common';
import { ChangeDetectionStrategy, Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { CanDeactivateFn, provideRouter, Route, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Subject } from 'rxjs';
import { keepHistoryWhenNavigationIsCancelled } from './app.config';
import { Session } from './core/auth';
import { confirmDraftDeparture, confirmPosDeparture } from './core/pos-draft.guard';
import { User } from './core/models';
import { onlineBookingLeaveGuard } from './features/online-booking/online-booking-leave.guard';

const staff = { id: 'staff', name: 'Pessoa de teste', roles: ['Admin'] } as User;

/** The user's answer to the «Continuar a editar» / «Sair sem guardar» prompt. */
let answer: Subject<boolean>;

@Component({
  selector: 'gf-home-stub',
  template: 'Início',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
class Home {}

// One stub per guard family: the real guard runs, only the page answering the prompt is faked.
@Component({
  selector: 'gf-dirty-stub',
  template: 'Rascunho',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
class DirtyPage {
  confirmLeaving = () => answer.toPromise().then((leave) => leave === true);
  confirmEstablishmentSwitch = () => Promise.resolve(true);
  hasUnsavedChanges = () => true;
  requestLeaveConfirmation = () => answer.asObservable();
}

const guards: Record<string, CanDeactivateFn<DirtyPage>> = {
  'rascunho do POS': confirmPosDeparture,
  'definições da marcação online': onlineBookingLeaveGuard,
  'rota de formulário': confirmDraftDeparture,
};

function configure(guard: CanDeactivateFn<DirtyPage>) {
  const routes: Route[] = [
    { path: 'inicio', component: Home },
    { path: 'rascunho', component: DirtyPage, canDeactivate: [guard] },
  ];
  TestBed.configureTestingModule({
    providers: [provideRouter(routes, keepHistoryWhenNavigationIsCancelled)],
  });
  TestBed.inject(Session).user.set(staff);
}

/** Opens /inicio then /rascunho and presses Back, leaving the guard prompt pending. */
async function pressBackOnDirtyPage(): Promise<{ router: Router; location: Location }> {
  const router = TestBed.inject(Router);
  const location = TestBed.inject(Location);
  router.initialNavigation();
  const harness = await RouterTestingHarness.create('/inicio');
  await harness.navigateByUrl('/rascunho');
  answer = new Subject<boolean>();
  location.back();
  await vi.waitFor(() => expect(router.getCurrentNavigation()).not.toBeNull());
  return { router, location };
}

async function settle(router: Router) {
  await vi.waitFor(() => expect(router.getCurrentNavigation()).toBeNull());
}

describe('Voltar do browser cancelado pelo aviso de alterações por guardar', () => {
  it.each(Object.keys(guards))(
    '%s: continuar a editar mantém a página, o rascunho e o histórico para um novo Voltar',
    async (name) => {
      configure(guards[name]);
      const { router, location } = await pressBackOnDirtyPage();

      answer.next(false);
      answer.complete();
      await settle(router);
      expect(location.path()).toBe('/rascunho');
      expect(router.url).toBe('/rascunho');

      answer = new Subject<boolean>();
      location.back();
      await vi.waitFor(() => expect(router.getCurrentNavigation()).not.toBeNull());
      answer.next(true);
      answer.complete();
      await settle(router);
      expect(location.path()).toBe('/inicio');
      expect(router.url).toBe('/inicio');
    },
  );

  it('sair sem guardar no Voltar abre a página anterior', async () => {
    configure(confirmDraftDeparture);
    const { router, location } = await pressBackOnDirtyPage();

    answer.next(true);
    answer.complete();
    await settle(router);
    expect(location.path()).toBe('/inicio');
  });
});
