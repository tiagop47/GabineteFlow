import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from '../../app.routes';
import { Session } from '../../core/auth';
import { Account } from './account';

describe('A minha conta', () => {
  const user = {
    id: 'u',
    name: 'Sofia',
    roles: ['Practitioner'],
    capabilities: ['Agenda.ReadOwn'],
    clinicId: 'c',
    clinicName: 'Gabinete',
    timeZone: 'Europe/Lisbon',
  };
  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [provideRouter(routes), provideHttpClient(), provideHttpClientTesting()],
    });
  });
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('com palavra-passe reposta por outra pessoa, qualquer rota leva a /conta', async () => {
    TestBed.inject(Session).user.set({ ...user, mustChangePassword: true });
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/agenda');
    expect(TestBed.inject(Router).url).toBe('/conta?returnUrl=%2Fagenda');
    expect(harness.routeNativeElement?.textContent).toContain('Escolha a sua palavra-passe');
    expect(harness.routeNativeElement?.textContent).toContain('Terminar sessão');
  });

  it('depois de guardar numa mudança forçada, regressa ao ecrã que ficou bloqueado', async () => {
    const session = TestBed.inject(Session);
    session.user.set({ ...user, mustChangePassword: true });
    const harness = await RouterTestingHarness.create();
    const component = await harness.navigateByUrl('/conta?returnUrl=%2Fagenda', Account);
    component['form'].setValue({
      currentPassword: 'Gf!TEMP-0001a9',
      newPassword: 'Forte-Palavra-123',
      confirmation: 'Forte-Palavra-123',
    });
    const pending = component['submit']();
    const http = TestBed.inject(HttpTestingController);
    http
      .expectOne('/api/auth/change-password')
      .flush(null, { status: 204, statusText: 'No Content' });
    await vi.waitFor(() =>
      http.expectOne('/api/auth/me').flush({ ...user, mustChangePassword: false }),
    );
    await pending;
    expect(TestBed.inject(Router).url).toBe('/agenda');
    // Landing on the agenda triggers the shell list and the agenda range.
    await vi.waitFor(() => http.expectOne('/api/auth/establishments').flush([]));
    await vi.waitFor(() =>
      http.expectOne((request) => request.url === '/api/appointments').flush([]),
    );
  });

  it('ignora um destino externo e cai em Hoje depois de guardar', async () => {
    const session = TestBed.inject(Session);
    session.user.set({ ...user, mustChangePassword: true });
    const harness = await RouterTestingHarness.create();
    const component = await harness.navigateByUrl(
      '/conta?returnUrl=https%3A%2F%2Fexemplo.pt%2Ffora',
      Account,
    );
    component['form'].setValue({
      currentPassword: 'Gf!TEMP-0001a9',
      newPassword: 'Forte-Palavra-123',
      confirmation: 'Forte-Palavra-123',
    });
    const pending = component['submit']();
    const http = TestBed.inject(HttpTestingController);
    http
      .expectOne('/api/auth/change-password')
      .flush(null, { status: 204, statusText: 'No Content' });
    await vi.waitFor(() =>
      http.expectOne('/api/auth/me').flush({ ...user, mustChangePassword: false }),
    );
    await pending;
    expect(TestBed.inject(Router).url).toBe('/hoje');
    await vi.waitFor(() => http.expectOne('/api/auth/establishments').flush([]));
    await vi.waitFor(() =>
      http.expectOne('/api/today').flush({
        date: '2026-11-07',
        timeZone: 'Europe/Lisbon',
        now: new Date().toISOString(),
        agenda: {
          total: 0,
          pendingConfirmation: 0,
          confirmed: 0,
          completed: 0,
          remaining: 0,
          appointments: [],
        },
        attention: [],
      }),
    );
  });

  it('termina a sessão a partir da mudança forçada sem guardar nada', async () => {
    TestBed.inject(Session).user.set({ ...user, mustChangePassword: true });
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/conta', Account);
    const link = Array.from(harness.routeNativeElement!.querySelectorAll('a')).find((a) =>
      a.textContent?.includes('Terminar sessão'),
    );
    expect(link).toBeDefined();
    link!.click();
    const http = TestBed.inject(HttpTestingController);
    await vi.waitFor(() =>
      http
        .expectOne((request) => request.url === '/api/auth/logout')
        .flush(null, { status: 204, statusText: 'No Content' }),
    );
    await vi.waitFor(() => expect(TestBed.inject(Router).url).toBe('/entrar'));
    http.expectNone('/api/auth/change-password');
  });

  it('recusa palavras-passe fracas ou diferentes sem chamar a API', async () => {
    TestBed.inject(Session).user.set(user);
    const harness = await RouterTestingHarness.create();
    const component = await harness.navigateByUrl('/conta', Account);
    component['form'].setValue({
      currentPassword: 'x',
      newPassword: 'fracafracafraca',
      confirmation: 'fracafracafraca',
    });
    await component['submit']();
    component['form'].setValue({
      currentPassword: 'x',
      newPassword: 'Forte-Palavra-123',
      confirmation: 'Outra-Palavra-1',
    });
    await component['submit']();
    TestBed.inject(HttpTestingController).expectNone('/api/auth/change-password');
    expect(component['form'].invalid).toBe(true);
  });

  it('muda a palavra-passe, recarrega a sessão e segue para Hoje', async () => {
    const session = TestBed.inject(Session);
    session.user.set({ ...user, mustChangePassword: true });
    const harness = await RouterTestingHarness.create();
    const component = await harness.navigateByUrl('/conta', Account);
    component['form'].setValue({
      currentPassword: 'Gf!TEMP-0001a9',
      newPassword: 'Forte-Palavra-123',
      confirmation: 'Forte-Palavra-123',
    });
    const pending = component['submit']();
    const http = TestBed.inject(HttpTestingController);
    const change = http.expectOne('/api/auth/change-password');
    expect(change.request.body).toEqual({
      currentPassword: 'Gf!TEMP-0001a9',
      newPassword: 'Forte-Palavra-123',
    });
    change.flush(null, { status: 204, statusText: 'No Content' });
    await vi.waitFor(() =>
      http.expectOne('/api/auth/me').flush({ ...user, mustChangePassword: false }),
    );
    await pending;
    expect(session.user()?.mustChangePassword).toBe(false);
    expect(TestBed.inject(Router).url).toBe('/hoje');
    // The default screen and the shell request the day and the establishment list right after landing.
    await vi.waitFor(() => http.expectOne('/api/auth/establishments').flush([]));
    await vi.waitFor(() =>
      http.expectOne('/api/today').flush({
        date: '2026-11-07',
        timeZone: 'Europe/Lisbon',
        now: new Date().toISOString(),
        agenda: {
          total: 0,
          pendingConfirmation: 0,
          confirmed: 0,
          completed: 0,
          remaining: 0,
          appointments: [],
        },
        attention: [],
      }),
    );
  });

  it('mostra o erro do servidor quando a palavra-passe atual está errada', async () => {
    TestBed.inject(Session).user.set(user);
    const harness = await RouterTestingHarness.create();
    const component = await harness.navigateByUrl('/conta', Account);
    component['form'].setValue({
      currentPassword: 'errada',
      newPassword: 'Forte-Palavra-123',
      confirmation: 'Forte-Palavra-123',
    });
    const pending = component['submit']();
    const http = TestBed.inject(HttpTestingController);
    http
      .expectOne('/api/auth/change-password')
      .flush(
        { code: 'InvalidPasswordChange', title: 'A palavra-passe atual está errada.' },
        { status: 400, statusText: 'Bad Request' },
      );
    await pending;
    expect(component['error']()).toContain('errada');
    expect(TestBed.inject(Router).url).toBe('/conta');
  });
});
