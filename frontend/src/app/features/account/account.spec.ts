import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from '../../app.routes';
import { Session } from '../../core/auth';
import { Account } from './account';

describe('A minha conta', () => {
  const originalShowModal = Object.getOwnPropertyDescriptor(
    HTMLDialogElement.prototype,
    'showModal',
  );
  const originalClose = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'close');

  beforeAll(() => {
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
      configurable: true,
      value(this: HTMLDialogElement) {
        this.setAttribute('open', '');
      },
    });
    Object.defineProperty(HTMLDialogElement.prototype, 'close', {
      configurable: true,
      value(this: HTMLDialogElement) {
        this.removeAttribute('open');
      },
    });
  });

  afterAll(() => {
    if (originalShowModal)
      Object.defineProperty(HTMLDialogElement.prototype, 'showModal', originalShowModal);
    else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
    if (originalClose) Object.defineProperty(HTMLDialogElement.prototype, 'close', originalClose);
    else Reflect.deleteProperty(HTMLDialogElement.prototype, 'close');
  });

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
    const logout = Array.from(harness.routeNativeElement!.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Terminar sessão'),
    );
    expect(logout?.classList.contains('min-h-11')).toBe(true);
    logout!.click();
    logout!.click();
    harness.detectChanges();
    const submit =
      harness.routeNativeElement!.querySelector<HTMLButtonElement>('button[type="submit"]')!;
    expect(submit.textContent).toContain('Guardar palavra-passe');
    expect(submit.disabled).toBe(true);
    expect(submit.getAttribute('aria-busy')).toBeNull();
    expect(submit.classList.contains('disabled:opacity-100')).toBe(false);
    expect(logout!.disabled).toBe(true);
    expect(logout!.getAttribute('aria-busy')).toBe('true');
    expect(logout!.classList.contains('disabled:opacity-100')).toBe(true);
    expect(logout!.textContent).toContain('A terminar sessão…');
    const http = TestBed.inject(HttpTestingController);
    await vi.waitFor(() =>
      http
        .expectOne((request) => request.url === '/api/auth/logout')
        .flush(null, { status: 204, statusText: 'No Content' }),
    );
    await vi.waitFor(() => expect(TestBed.inject(Router).url).toBe('/entrar'));
    http.expectNone('/api/auth/change-password');
  });

  it('preserva a palavra-passe em edição ao cancelar a saída da sessão', async () => {
    TestBed.inject(Session).user.set({ ...user, mustChangePassword: true });
    const harness = await RouterTestingHarness.create('/conta');
    const root = harness.routeNativeElement!;
    const password = root.querySelector<HTMLInputElement>('[formcontrolname="currentPassword"]')!;
    password.value = 'Gf!TEMP-0001a9';
    password.dispatchEvent(new Event('input'));
    const button = (label: string) =>
      Array.from(root.querySelectorAll('button')).find((candidate) =>
        candidate.textContent?.includes(label),
      )!;

    button('Terminar sessão').click();
    harness.detectChanges();
    button('Continuar a editar').click();
    await harness.fixture.whenStable();
    expect(TestBed.inject(Router).url).toBe('/conta');
    expect(password.value).toBe('Gf!TEMP-0001a9');
    const http = TestBed.inject(HttpTestingController);
    http.expectNone('/api/auth/logout');

    harness.detectChanges();
    button('Terminar sessão').click();
    harness.detectChanges();
    button('Sair sem guardar').click();
    await vi.waitFor(() =>
      http.expectOne('/api/auth/logout').flush(null, { status: 204, statusText: 'No Content' }),
    );
    await vi.waitFor(() => expect(TestBed.inject(Router).url).toBe('/entrar'));
  });

  it('só sinaliza a confirmação depois de passar pelo campo ou submeter', () => {
    TestBed.inject(Session).user.set(user);
    const fixture = TestBed.createComponent(Account);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;
    const password = host.querySelector<HTMLInputElement>('#account-new')!;
    const confirmation = host.querySelector<HTMLInputElement>('#account-confirm')!;
    const error = () => host.querySelector('#account-confirm-error')?.textContent?.trim();
    const type = (field: HTMLInputElement, value: string) => {
      field.focus();
      field.value = value;
      field.dispatchEvent(new Event('input'));
    };

    type(password, 'Forte-Palavra-123');
    password.blur();
    fixture.detectChanges();
    expect(confirmation.getAttribute('aria-invalid')).toBeNull();
    expect(error()).toBeUndefined();

    host.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    fixture.detectChanges();
    expect(confirmation.getAttribute('aria-invalid')).toBe('true');
    expect(error()).toBe('Confirme a nova palavra-passe.');

    fixture.componentInstance['form'].reset();
    type(password, 'Forte-Palavra-123');
    type(confirmation, 'Outra-Palavra-456');
    fixture.detectChanges();
    expect(confirmation.getAttribute('aria-invalid')).toBeNull();
    confirmation.blur();
    fixture.detectChanges();
    expect(error()).toBe('A confirmação não coincide.');
  });

  it('aplica a regra local de anel claro à marca focável de Conta', () => {
    TestBed.inject(Session).user.set(user);
    const fixture = TestBed.createComponent(Account);
    fixture.detectChanges();
    const brand = (fixture.nativeElement as HTMLElement).querySelector<HTMLAnchorElement>(
      '.intro a',
    )!;
    brand.focus();
    expect(document.activeElement).toBe(brand);
    expect(brand.classList.contains('min-h-10')).toBe(true);
    const rules = Array.from(document.styleSheets).flatMap((sheet) => Array.from(sheet.cssRules));
    expect(
      rules.some(
        (rule) =>
          'selectorText' in rule &&
          typeof rule.selectorText === 'string' &&
          rule.selectorText.endsWith(':focus-visible') &&
          brand.matches(rule.selectorText.replace(/:focus-visible$/, ':focus')) &&
          (rule as CSSStyleRule).style.getPropertyValue('outline-color').trim() ===
            'var(--color-brand-200)',
      ),
    ).toBe(true);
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

  it('usa as primitivas e associa erros e a regra da palavra-passe aos campos', async () => {
    TestBed.inject(Session).user.set(user);
    const fixture = TestBed.createComponent(Account);
    fixture.detectChanges();
    const component = fixture.componentInstance;
    component['form'].setValue({
      currentPassword: 'x',
      newPassword: 'fraca',
      confirmation: 'diferente',
    });
    await component['submit']();
    fixture.detectChanges();

    const input = fixture.nativeElement.querySelector('#account-new') as HTMLInputElement;
    expect(input.className).toContain('min-h-11'); // gfField primitive applied
    expect(input.getAttribute('aria-invalid')).toBe('true');
    const describedBy = input.getAttribute('aria-describedby') ?? '';
    expect(describedBy).toContain('account-password-rules');
    expect(describedBy).toContain('account-new-error');
    expect(fixture.nativeElement.querySelector('#account-password-rules')?.textContent).toContain(
      '15 caracteres',
    );
    expect(fixture.nativeElement.querySelector('#account-new-error')?.textContent).toContain(
      '15 caracteres',
    );

    const confirm = fixture.nativeElement.querySelector('#account-confirm') as HTMLInputElement;
    expect(confirm.getAttribute('aria-invalid')).toBe('true');
    expect(fixture.nativeElement.querySelector('#account-confirm-error')?.textContent).toContain(
      'não coincide',
    );

    const submit = fixture.nativeElement.querySelector('button[type="submit"]');
    expect(submit.className).toContain('inline-flex'); // gfButton primitive applied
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

  it('mostra a secção de PIN na própria conta quando existe staffMemberId e a mudança não é forçada', async () => {
    TestBed.inject(Session).user.set({
      ...user,
      roles: ['Admin'],
      staffMemberId: 'staff-self-1',
    });
    const fixture = TestBed.createComponent(Account);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;

    expect(host.textContent).toContain('PIN do tablet de assinatura');
    const setButton = Array.from(host.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Definir / alterar PIN'),
    )!;
    setButton.click();
    fixture.detectChanges();

    const [pinInput, confirmInput] = Array.from(
      host.querySelectorAll<HTMLInputElement>('dialog input'),
    );
    pinInput.value = '4321';
    pinInput.dispatchEvent(new Event('input'));
    confirmInput.value = '4321';
    confirmInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    host.querySelector<HTMLButtonElement>('dialog button[type="submit"]')!.click();
    const http = TestBed.inject(HttpTestingController);
    const req = http.expectOne('/api/team/members/staff-self-1/pin');
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({ pin: '4321' });
    req.flush(null, { status: 204, statusText: 'No Content' });

    await fixture.whenStable();
    fixture.detectChanges();
    expect(host.textContent).toContain('PIN guardado.');
  });

  it('oculta a secção de PIN sem staffMemberId ou durante mudança forçada de palavra-passe', () => {
    const session = TestBed.inject(Session);
    session.user.set({ ...user, roles: ['Admin'], staffMemberId: null });
    const fixture = TestBed.createComponent(Account);
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).not.toContain(
      'PIN do tablet de assinatura',
    );

    session.user.set({
      ...user,
      roles: ['Admin'],
      staffMemberId: 'staff-self-1',
      mustChangePassword: true,
    });
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).not.toContain(
      'PIN do tablet de assinatura',
    );
  });

  it('oculta a secção de PIN a profissionais, que recebem sempre 403 nos endpoints de PIN', () => {
    const session = TestBed.inject(Session);
    session.user.set({ ...user, staffMemberId: 'staff-self-1' });
    const fixture = TestBed.createComponent(Account);
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).not.toContain(
      'PIN do tablet de assinatura',
    );
  });

  it('mostra a secção de PIN ao líder da organização', () => {
    TestBed.inject(Session).user.set({
      ...user,
      organizationRole: 'Leader',
      staffMemberId: 'staff-self-1',
    });
    const fixture = TestBed.createComponent(Account);
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain(
      'PIN do tablet de assinatura',
    );
  });

  it('permite mostrar e ocultar os três campos de palavra-passe da conta', () => {
    TestBed.inject(Session).user.set(user);
    const fixture = TestBed.createComponent(Account);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;

    for (const id of ['account-current', 'account-new', 'account-confirm']) {
      const input = host.querySelector<HTMLInputElement>(`#${id}`)!;
      const wrapper = input.closest('gf-password-field');
      const toggle = wrapper?.querySelector<HTMLButtonElement>(
        'button[aria-label="Mostrar palavra-passe"]',
      );
      expect(wrapper).not.toBeNull();
      expect(toggle).not.toBeNull();
      expect(input.type).toBe('password');
      toggle!.click();
      fixture.detectChanges();
      expect(input.type).toBe('text');
    }
  });
});
