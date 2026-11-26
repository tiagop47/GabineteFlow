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
