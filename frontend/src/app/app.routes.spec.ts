import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router, UrlTree } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Subject } from 'rxjs';
import { inject } from '@angular/core';
import { ACCESS_DENIED_NOTIFIER, administrator, Session } from './core/auth';
import { ToastService } from './shared/ui/toast';
import { routes } from './app.routes';
import { PublicHome } from './features/online-booking/public-home';
import { PublicAppointmentConfirmation } from './features/public-confirmation/public-appointment-confirmation';
import { PublicWaitlistOffer } from './features/public-waitlist-offer/public-waitlist-offer';
import { EquipmentPage } from './features/equipment/equipment';

@Component({ template: 'Página com rascunho', changeDetection: ChangeDetectionStrategy.OnPush })
class DraftTestPage {
  readonly pending = signal(false);
  private readonly answer = new Subject<boolean>();
  hasUnsavedChanges() {
    return true;
  }
  requestLeaveConfirmation() {
    this.pending.set(true);
    return this.answer;
  }
  chooseLeave(leave: boolean) {
    this.pending.set(false);
    this.answer.next(leave);
  }
}

@Component({ template: 'Outra página', changeDetection: ChangeDetectionStrategy.OnPush })
class DestinationTestPage {}

describe('Rotas públicas da aplicação', () => {
  it('carrega vaga/:token sem autenticação e antes do shell', async () => {
    const route = routes.find((r) => r.path === 'vaga/:token')!;
    const shell = routes.find((r) => r.path === '' && r.loadComponent)!;
    expect(routes.indexOf(route)).toBeLessThan(routes.indexOf(shell));
    expect(route.canActivate).toBeUndefined();
    expect(route.canMatch).toBeUndefined();
    expect(route.title).toBe('Oferta de vaga · GabineteFlow');
    expect(await route.loadComponent!()).toBe(PublicWaitlistOffer);
  });

  it('carrega confirmar/:token sem autenticação e antes do shell', async () => {
    const route = routes.find((r) => r.path === 'confirmar/:token')!;
    const shell = routes.find((r) => r.path === '' && r.loadComponent)!;
    expect(routes.indexOf(route)).toBeLessThan(routes.indexOf(shell));
    expect(route.canActivate).toBeUndefined();
    expect(route.canMatch).toBeUndefined();
    expect(route.title).toBe('Confirmar consulta · GabineteFlow');
    expect(await route.loadComponent!()).toBe(PublicAppointmentConfirmation);
  });

  it('expõe g/:slug de forma anónima, fora do shell autenticado e com carregamento lazy', async () => {
    const route = routes.find((r) => r.path === 'g/:slug');
    expect(route).toBeDefined();
    expect(route?.canActivate).toBeUndefined();
    expect(typeof route?.loadComponent).toBe('function');
    const component = await route!.loadComponent!();
    expect(component).toBe(PublicHome);
  });

  it('CX-119 explains the refusal and offers a permitted next destination', () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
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
      ],
    });
    const router = TestBed.inject(Router);
    const session = TestBed.inject(Session);
    session.user.set({
      id: 'employee',
      name: 'Receção',
      roles: ['Reception'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
      capabilities: [],
    });
    const navigate = vi.spyOn(router, 'navigate').mockResolvedValue(true);
    const redirect = TestBed.runInInjectionContext(() =>
      administrator(router.routerState.snapshot.root, router.routerState.snapshot),
    ) as UrlTree;
    expect(router.serializeUrl(redirect)).toBe('/meu-gabinete');
    const notice = TestBed.inject(ToastService).toasts()[0];
    expect(notice.message).toContain('Esta página exige acesso de administrador');
    notice.action?.();
    expect(navigate).toHaveBeenCalledWith(['/conta']);
  });

  it('regista /equipamentos dentro do shell com guarda de administrador', async () => {
    const shell = routes.find((r) => r.path === '' && r.loadComponent);
    const route = shell?.children?.find((r) => r.path === 'equipamentos');
    expect(route).toBeDefined();
    expect(route?.canActivate?.length).toBeGreaterThan(0);
    expect(typeof route?.loadComponent).toBe('function');
    const component = await route!.loadComponent!();
    expect(component).toBe(EquipmentPage);
  });

  it('volta a verificar o acesso de todas as páginas protegidas depois de mudar de gabinete', () => {
    const shell = routes.find((r) => r.path === '' && r.loadComponent);
    const guarded = shell?.children?.filter((r) => r.canActivate?.length) ?? [];
    expect(guarded.map((r) => r.path)).toEqual(
      expect.arrayContaining(['vendas', 'vendas/historico', 'artigos', 'marcacao-online']),
    );
    const stale = guarded.filter((r) => r.runGuardsAndResolvers !== 'always').map((r) => r.path);
    expect(stale).toEqual([]);
  });
});

describe('Saída das páginas com rascunhos', () => {
  function configure(path: string) {
    const shell = routes.find((route) => route.path === '' && route.loadComponent);
    const guarded = shell?.children?.find((route) => route.path === path);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          {
            path,
            component: DraftTestPage,
            canDeactivate: guarded?.canDeactivate,
            runGuardsAndResolvers: 'always',
          },
          ...['hoje', 'bloqueado', 'entrar', 'assinar', 'estabelecimentos'].map((destination) => ({
            path: destination,
            component: DestinationTestPage,
          })),
        ]),
      ],
    });
    const session = TestBed.inject(Session);
    session.user.set({
      id: 'employee',
      name: 'Receção',
      roles: ['Reception'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });
    return session;
  }

  it.each(['agenda', 'horarios', 'relatorios'])(
    'mantém /%s ao rejeitar a saída e navega quando o utilizador confirma',
    async (path) => {
      configure(path);
      const harness = await RouterTestingHarness.create();
      const page = await harness.navigateByUrl('/' + path, DraftTestPage);
      const router = TestBed.inject(Router);

      await router.navigateByUrl('/' + path + '?date=2030-01-07');
      expect(page.pending()).toBe(false);

      const denied = router.navigateByUrl('/hoje');
      await vi.waitFor(() => expect(page.pending()).toBe(true));
      page.chooseLeave(false);
      expect(await denied).toBe(false);
      expect(router.url).toBe('/' + path + '?date=2030-01-07');

      const allowed = router.navigateByUrl('/hoje');
      await vi.waitFor(() => expect(page.pending()).toBe(true));
      page.chooseLeave(true);
      expect(await allowed).toBe(true);
      expect(router.url).toBe('/hoje');
    },
  );

  it.each(['bloqueado', 'entrar', 'assinar', 'estabelecimentos', 'hoje'])(
    'deixa passar /%s diretamente em bloqueio, saída, assinatura, seleção de gabinete ou sem sessão',
    async (destination) => {
      const session = configure('agenda');
      const harness = await RouterTestingHarness.create();
      const page = await harness.navigateByUrl('/agenda', DraftTestPage);
      if (destination === 'hoje') session.user.set(null);
      await harness.navigateByUrl('/' + destination, DestinationTestPage);
      expect(page.pending()).toBe(false);
    },
  );
});
