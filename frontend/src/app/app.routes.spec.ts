import { TestBed } from '@angular/core/testing';
import { provideRouter, Router, UrlTree } from '@angular/router';
import { administrator, Session } from './core/auth';
import { ToastService } from './shared/ui/toast';
import { routes } from './app.routes';
import { PublicHome } from './features/online-booking/public-home';
import { EquipmentPage } from './features/equipment/equipment';

describe('Rotas públicas da aplicação', () => {
  it('expõe g/:slug de forma anónima, fora do shell autenticado e com carregamento lazy', async () => {
    const route = routes.find((r) => r.path === 'g/:slug');
    expect(route).toBeDefined();
    expect(route?.canActivate).toBeUndefined();
    expect(typeof route?.loadComponent).toBe('function');
    const component = await route!.loadComponent!();
    expect(component).toBe(PublicHome);
  });

  it('CX-119 explains the refusal and offers a permitted next destination', () => {
    TestBed.configureTestingModule({ providers: [provideRouter([])] });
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
});
