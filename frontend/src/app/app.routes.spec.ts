import { routes } from './app.routes';
import { PublicHome } from './features/online-booking/public-home';

describe('Rotas públicas da aplicação', () => {
  it('expõe g/:slug de forma anónima, fora do shell autenticado e com carregamento lazy', async () => {
    const route = routes.find((r) => r.path === 'g/:slug');
    expect(route).toBeDefined();
    expect(route?.canActivate).toBeUndefined();
    expect(typeof route?.loadComponent).toBe('function');
    const component = await route!.loadComponent!();
    expect(component).toBe(PublicHome);
  });
});
