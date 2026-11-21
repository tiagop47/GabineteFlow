import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { PatientPortal } from './patient-portal';
import { PatientPortalSessionSync } from './patient-portal-session-sync';

describe('Área de cliente', () => {
  const endpoint = '/api/patient-portal/session/gabinete';
  const bookingPage = '/api/public/booking/gabinete';
  const privacy = '/api/public/booking/gabinete/privacy';
  let fixture: ComponentFixture<PatientPortal>;
  let http: HttpTestingController;
  let previousUrl: string;

  async function settle() {
    await new Promise<void>((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
  }

  function syncSession(event: { type: 'logout' } | { type: 'changed'; slug?: string }) {
    window.dispatchEvent(
      new StorageEvent('storage', {
        key: 'gabineteflow.patient-portal-session-event',
        newValue: JSON.stringify({ id: crypto.randomUUID(), senderId: 'other-tab', ...event }),
      }),
    );
  }

  function requestList(serviceName: string) {
    return {
      timeZone: 'Europe/Lisbon',
      hasMore: false,
      items: [
        {
          id: 'pedido-sintetico',
          startsAt: '2099-05-10T10:00:00Z',
          serviceName,
          practitionerName: 'Ana',
          status: 'Accepted',
        },
      ],
    };
  }

  beforeEach(() => {
    previousUrl = location.href;
    TestBed.configureTestingModule({
      imports: [PatientPortal],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    fixture = TestBed.createComponent(PatientPortal);
    fixture.componentRef.setInput('slug', 'gabinete');
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
    history.replaceState(null, '', previousUrl);
    fixture.destroy();
  });

  it('pede o link com email e apresenta uma resposta neutra sem duplicar pedidos públicos', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({
      clinicName: 'Gabinete de teste',
      privacyNotice: 'Responsável: Gabinete de teste <privacidade>',
    });
    http.expectNone(privacy);
    http.expectOne(endpoint).flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('gf-public-header header')?.classList.contains('max-w-3xl')).toBe(
      true,
    );
    expect(root.querySelector('a[href="/marcar/gabinete"]')?.textContent).toContain(
      'Marcação online',
    );
    const summary = root.querySelector('summary') as HTMLElement;
    expect(summary.textContent).toContain('Privacidade e cookies');
    summary.click();
    expect(root.textContent).toContain('Gabinete de teste <privacidade>');
    expect(root.querySelector('privacidade')).toBeNull();
    const form = root.querySelector('form') as HTMLFormElement;
    const email = form.querySelector('input')!;
    email.value = 'pessoa@example.invalid';
    email.dispatchEvent(new Event('input'));
    form.dispatchEvent(new Event('submit'));
    http.expectOne('/api/auth/csrf').flush({ token: 'anonymous' });
    await settle();
    const request = http.expectOne(endpoint + '/link');
    expect(request.request.body).toEqual({ email: 'pessoa@example.invalid' });
    expect(request.request.headers.get('X-CSRF-TOKEN')).toBe('anonymous');
    request.flush(null, { status: 202, statusText: 'Accepted' });
    await settle();
    expect(root.textContent).toContain('Consulte o seu email');
  });

  it('repete apenas a leitura da sessão quando a verificação inicial falha', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste' });
    http.expectOne(endpoint).flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('input[type=email]')).toBeNull();
    const retry = Array.from(root.querySelectorAll('button')).find((button) =>
      button.textContent.includes('Voltar a verificar sessão'),
    );
    expect(retry).toBeDefined();
    retry!.click();
    const session = http.expectOne({ method: 'GET', url: endpoint });
    http.expectNone(endpoint + '/link');
    session.flush({ token: 'portal-test' });
    await settle();
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Consulta de teste'));
    await settle();
    expect(root.textContent).toContain('Consulta de teste');
    expect(root.querySelector('[role=alert]')).toBeNull();
  });

  it('retira o segredo do endereço e só o consome depois de confirmar', async () => {
    history.replaceState(null, '', '/marcar/gabinete/conta#link=token-de-teste');
    fixture.detectChanges();
    http.expectOne(bookingPage).flush(null, { status: 503, statusText: 'Unavailable' });
    http.expectNone(privacy);
    await settle();
    expect(location.hash).toBe('');
    http.expectNone(endpoint + '/redeem');
    const button = fixture.nativeElement.querySelector('button') as HTMLButtonElement;
    button.click();
    http.expectOne('/api/auth/csrf').flush({ token: 'anonymous' });
    await settle();
    const request = http.expectOne(endpoint + '/redeem');
    expect(request.request.body).toEqual({ token: 'token-de-teste' });
    request.flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();
    expect(fixture.nativeElement.textContent).toContain('Peça um novo link de acesso');
    expect(fixture.nativeElement.querySelector('input[type=email]')).not.toBeNull();
  });

  it('difunde a troca de conta logo após o link iniciar a sessão', async () => {
    const broadcast = vi.spyOn(TestBed.inject(PatientPortalSessionSync), 'broadcastSessionChanged');
    history.replaceState(null, '', '/marcar/gabinete/conta#link=token-de-teste');
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    (fixture.nativeElement.querySelector('button') as HTMLButtonElement).click();
    http.expectOne('/api/auth/csrf').flush({ token: 'anonymous' });
    await settle();
    http.expectOne(endpoint + '/redeem').flush(null, { status: 204, statusText: 'No Content' });
    await settle();

    const pendingRestore = http.expectOne(endpoint);
    expect(broadcast).toHaveBeenCalledWith('gabinete');
    pendingRestore.flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();
  });

  it('mostra estado e hora no fuso do gabinete, pagina e permite repetir uma falha', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectNone(privacy);
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    expect(fixture.nativeElement.textContent).toContain('A carregar os pedidos');
    http.expectOne(endpoint + '/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      hasMore: true,
      items: [
        {
          id: 'pedido-1',
          startsAt: '2026-07-10T13:00:00Z',
          serviceName: 'Avaliação',
          practitionerName: 'Ana',
          status: 'Pending',
        },
      ],
    });
    await settle();
    expect(fixture.nativeElement.textContent).toContain('Avaliação');
    expect(fixture.nativeElement.textContent).toContain('Aguarda confirmação');
    expect(fixture.nativeElement.querySelector('time').textContent).toContain('14:00');
    const click = (label: string) =>
      Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button'))
        .find((button) => button.textContent?.includes(label))!
        .click();
    click('Seguinte');
    expect(document.activeElement?.textContent).toContain('Os meus pedidos');
    http
      .expectOne(endpoint + '/requests?page=2')
      .flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();
    expect(fixture.nativeElement.textContent).toContain('Não foi possível carregar os pedidos');
    click('Tentar novamente');
    expect(document.activeElement?.textContent).toContain('Os meus pedidos');
    http.expectOne(endpoint + '/requests?page=2').flush({
      timeZone: 'Europe/Lisbon',
      hasMore: false,
      items: [],
    });
    await settle();
    expect(fixture.nativeElement.textContent).toContain('Não há mais pedidos nesta página');
  });

  it('ordena os pedidos por grupo e conserva os estados finais futuros em Anteriores', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectNone(privacy);
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    const day = 24 * 60 * 60 * 1000;
    const soon = new Date(Date.now() + 2 * day).toISOString();
    const later = new Date(Date.now() + 7 * day).toISOString();
    const futureCancelled = new Date(Date.now() + 5 * day).toISOString();
    const futureCompleted = new Date(Date.now() + 4 * day).toISOString();
    const futureNoShow = new Date(Date.now() + 3 * day).toISOString();
    const recentPast = new Date(Date.now() - 1 * day).toISOString();
    const olderPast = new Date(Date.now() - 10 * day).toISOString();
    http.expectOne(endpoint + '/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      hasMore: false,
      items: [
        {
          id: 'futuro-longe',
          startsAt: later,
          serviceName: 'Consulta sexta',
          practitionerName: 'Ana',
          status: 'Accepted',
        },
        {
          id: 'futuro-cancelado',
          startsAt: futureCancelled,
          serviceName: 'Cancelada futura',
          practitionerName: 'Ana',
          status: 'Cancelled',
        },
        {
          id: 'futuro-concluido',
          startsAt: futureCompleted,
          serviceName: 'Concluída futura',
          practitionerName: 'Rui',
          status: 'Completed',
        },
        {
          id: 'futuro-falta',
          startsAt: futureNoShow,
          serviceName: 'Falta futura',
          practitionerName: 'Ana',
          status: 'NoShow',
        },
        {
          id: 'futuro-perto',
          startsAt: soon,
          serviceName: 'Consulta segunda',
          practitionerName: 'Ana',
          status: 'Pending',
        },
        {
          id: 'passado-antigo',
          startsAt: olderPast,
          serviceName: 'Consulta antiga',
          practitionerName: 'Rui',
          status: 'NoShow',
        },
        {
          id: 'passado-recente',
          startsAt: recentPast,
          serviceName: 'Consulta recente',
          practitionerName: 'Rui',
          status: 'Accepted',
        },
      ],
    });
    await settle();
    const root = fixture.nativeElement as HTMLElement;
    const header = root.querySelector('gf-public-header')!;
    expect(header.textContent).toContain('Gabinete de teste');
    expect(header.querySelector('header')?.classList.contains('max-w-3xl')).toBe(true);
    expect(
      Array.from(header.querySelectorAll('a[href="/g/gabinete"]')).some((link) =>
        link.textContent?.includes('Página inicial'),
      ),
    ).toBe(true);
    const bookingLinks = Array.from(root.querySelectorAll('main a[href^="/marcar/gabinete"]'));
    expect(bookingLinks).toHaveLength(1);
    expect(bookingLinks[0].getAttribute('href')).toBe('/marcar/gabinete?conta=1');
    expect(bookingLinks[0].textContent).toContain('Fazer um pedido');
    expect(root.querySelector('time')?.textContent?.trim()).toMatch(/^\p{Lu}/u);
    const upcomingItems = Array.from(
      root.querySelectorAll('section[aria-labelledby="portal-upcoming-title"] li'),
    ).map((li) => li.textContent?.trim() ?? '');
    const pastItems = Array.from(
      root.querySelectorAll('section[aria-labelledby="portal-past-title"] li'),
    ).map((li) => li.textContent?.trim() ?? '');

    expect(upcomingItems).toHaveLength(2);
    expect(upcomingItems[0]).toContain('Consulta segunda');
    expect(upcomingItems[1]).toContain('Consulta sexta');

    expect(pastItems).toHaveLength(5);
    expect(pastItems[0]).toContain('Cancelada futura');
    expect(pastItems[1]).toContain('Concluída futura');
    expect(pastItems[2]).toContain('Falta futura');
    expect(pastItems[3]).toContain('Consulta recente');
    expect(pastItems[4]).toContain('Consulta antiga');
  });
  it('mostra o estado vazio quando ainda não há pedidos, mesmo se a identidade pública falhar', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush(null, { status: 503, statusText: 'Unavailable' });
    http.expectNone(privacy);
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    http.expectOne(endpoint + '/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      hasMore: false,
      items: [],
    });
    await settle();
    expect(fixture.nativeElement.querySelector('gf-empty-state').textContent).toContain(
      'Ainda não tem pedidos',
    );
    expect(fixture.nativeElement.querySelector('gf-public-header a').textContent).toContain(
      'Página inicial',
    );
    expect(fixture.nativeElement.querySelector('main a[href^="/marcar/gabinete"]')).toBeNull();
  });

  it('oculta a CTA de marcação quando os pedidos estão pausados (404) e mantém acesso, histórico e aviso de privacidade', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush(null, { status: 404, statusText: 'Not Found' });
    http.expectOne(privacy).flush({
      privacyNotice: 'Responsável: Gabinete em pausa (aviso sintético)',
    });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    http.expectOne(endpoint + '/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      hasMore: false,
      items: [
        {
          id: 'pedido-pausado',
          startsAt: '2026-07-10T13:00:00Z',
          serviceName: 'Avaliação em pausa',
          practitionerName: 'Ana',
          status: 'Accepted',
        },
      ],
    });
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Avaliação em pausa');
    expect(root.querySelector('main a[href^="/marcar/gabinete"]')).toBeNull();
    expect(root.textContent).not.toContain('Fazer um pedido');
    expect(root.querySelector('gf-public-header a[href="/g/gabinete"]')?.textContent).toContain(
      'Página inicial',
    );
    (root.querySelector('summary') as HTMLElement).click();
    expect(root.textContent).toContain('Responsável: Gabinete em pausa (aviso sintético)');
  });

  it('oculta a ligação Marcação online sem sessão em pausa (404) e aplica fallback seguro se a privacidade falhar', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush(null, { status: 404, statusText: 'Not Found' });
    http.expectOne(privacy).flush(null, { status: 503, statusText: 'Unavailable' });
    http.expectOne(endpoint).flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('a[href="/marcar/gabinete"]')).toBeNull();
    expect(root.querySelector('input#portal-email')).not.toBeNull();
    (root.querySelector('summary') as HTMLElement).click();
    expect(root.textContent).toContain('O aviso de privacidade do gabinete está indisponível.');
  });

  it('só mostra a CTA quando a marcação pública responde 200 (incluindo deep link com página oculta)', async () => {
    fixture.detectChanges();
    const pendingBooking = http.expectOne(bookingPage);
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    http.expectOne(endpoint + '/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      hasMore: false,
      items: [],
    });
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('main a[href^="/marcar/gabinete"]')).toBeNull();

    pendingBooking.flush({ clinicName: 'Gabinete direto', privacyNotice: null });
    await settle();

    const bookingLink = root.querySelector('main a[href^="/marcar/gabinete"]');
    expect(bookingLink?.getAttribute('href')).toBe('/marcar/gabinete?conta=1');
    expect(bookingLink?.textContent).toContain('Fazer um pedido');
    http.expectNone('/api/public/booking/gabinete/home');
  });

  it('retira os pedidos visíveis quando a sessão muda noutro gabinete', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Consulta anterior'));
    await settle();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Consulta anterior');

    syncSession({ type: 'changed', slug: 'outro-gabinete' });
    await settle();

    expect(root.textContent).not.toContain('Consulta anterior');
    expect(root.querySelector('input#portal-email')).not.toBeNull();
    http.expectNone(endpoint);
  });

  it('ignora um restauro que responde depois de terminar a sessão noutro separador', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    const oldSession = http.expectOne(endpoint);

    syncSession({ type: 'logout' });
    await settle();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('input#portal-email')).not.toBeNull();

    oldSession.flush({ token: 'sessao-anterior' });
    await settle();
    http.expectNone(endpoint + '/requests?page=1');
    expect(root.querySelector('input#portal-email')).not.toBeNull();
  });

  it('carrega a lista da nova sessão com uma leitura anterior ainda pendente', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    const oldRequests = http.expectOne(endpoint + '/requests?page=1');

    syncSession({ type: 'changed', slug: 'gabinete' });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    const newRequests = http.expectOne(endpoint + '/requests?page=1');
    oldRequests.flush(requestList('Consulta anterior'));
    await settle();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('A carregar os pedidos');
    expect(root.textContent).not.toContain('Consulta anterior');

    newRequests.flush(requestList('Consulta atual'));
    await settle();
    expect(root.textContent).toContain('Consulta atual');
  });

  it('ignora uma resposta não autorizada da lista anterior com a nova sessão ativa', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    const oldRequests = http.expectOne(endpoint + '/requests?page=1');

    syncSession({ type: 'changed' });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Consulta atual'));
    await settle();

    oldRequests.flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Consulta atual');
    expect(root.querySelector('[role=alert]')).toBeNull();
  });

  it('ignora uma falha de restauro do gabinete anterior enquanto verifica o novo endereço', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    const oldSession = http.expectOne(endpoint);

    fixture.componentRef.setInput('slug', 'outro-gabinete');
    fixture.detectChanges();
    http.expectOne('/api/public/booking/outro-gabinete').flush({ clinicName: 'Outro gabinete' });
    const newSession = http.expectOne('/api/patient-portal/session/outro-gabinete');
    oldSession.flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('A verificar o acesso');
    expect(root.querySelector('[role=alert]')).toBeNull();

    newSession.flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();
    expect(root.querySelector('input#portal-email')).not.toBeNull();
  });

  it('difunde logout do portal em canal separado e limpa a sessão quando outro separador termina sessão', async () => {
    const setItem = vi.spyOn(Storage.prototype, 'setItem');
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();

    const inFlightRequests = http.expectOne(endpoint + '/requests?page=1');

    // Cross-tab portal logout arrives before /requests responds with 200 -> session cleared, delayed 200 ignored.
    window.dispatchEvent(
      new StorageEvent('storage', {
        key: 'gabineteflow.patient-portal-session-event',
        newValue: JSON.stringify({ id: 'evt-portal-1', senderId: 'other-tab', type: 'logout' }),
      }),
    );
    await settle();
    inFlightRequests.flush({
      timeZone: 'Europe/Lisbon',
      hasMore: false,
      items: [
        {
          id: 'req-late',
          startsAt: '2099-05-10T10:00:00Z',
          serviceName: 'Consulta atrasada',
          practitionerName: 'Ana Silva',
          status: 'Accepted',
        },
      ],
    });
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).not.toContain('Consulta atrasada');
    expect(root.querySelector('input#portal-email')).not.toBeNull();

    // Restore session and click "Terminar sessão" -> broadcasts portal logout only (never staff session key).
    fixture.componentInstance['session'].set('portal-csrf-2');
    fixture.detectChanges();
    const logoutBtn = Array.from(root.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Terminar sessão'),
    )!;
    logoutBtn.click();
    http
      .expectOne('/api/patient-portal/session/logout')
      .flush(null, { status: 204, statusText: 'No Content' });
    await settle();

    expect(
      setItem.mock.calls.some(([key]) => key === 'gabineteflow.patient-portal-session-event'),
    ).toBe(true);
    expect(setItem.mock.calls.some(([key]) => key === 'gabineteflow.session-event')).toBe(false);
    setItem.mockRestore();
  });

  it('mantém os pedidos da página atual quando a atualização falha com 503 e permite tentar novamente', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Consulta inicial'));
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    const clickButton = (label: string) =>
      Array.from(root.querySelectorAll('button'))
        .find((button) => button.textContent?.includes(label))!
        .click();

    clickButton('Atualizar pedidos');
    fixture.detectChanges();
    expect(document.activeElement?.textContent).toContain('Os meus pedidos');
    expect(root.textContent).toContain('A atualizar os pedidos…');
    expect(root.textContent).toContain('Consulta inicial');

    http
      .expectOne(endpoint + '/requests?page=1')
      .flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();

    expect(root.textContent).toContain('Consulta inicial');
    expect(root.querySelector('[role=alert]')?.textContent).toContain(
      'Não foi possível atualizar os pedidos. A mostrar a última leitura desta página.',
    );

    clickButton('Tentar novamente');
    expect(document.activeElement?.textContent).toContain('Os meus pedidos');
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Consulta atualizada'));
    await settle();

    expect(root.querySelector('[role=alert]')).toBeNull();
    expect(root.textContent).not.toContain('Consulta inicial');
    expect(root.textContent).toContain('Consulta atualizada');
    expect(root.textContent).toContain('Pedidos atualizados.');
  });

  it('nunca mostra pedidos antigos ao mudar de página ou quando a atualização devolve 401', async () => {
    const broadcastLogout = vi.spyOn(TestBed.inject(PatientPortalSessionSync), 'broadcastLogout');
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    http.expectOne(endpoint + '/requests?page=1').flush({
      ...requestList('Consulta página 1'),
      hasMore: true,
    });
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    const clickButton = (label: string) =>
      Array.from(root.querySelectorAll('button'))
        .find((button) => button.textContent?.includes(label))!
        .click();

    clickButton('Seguinte');
    fixture.detectChanges();
    expect(root.textContent).not.toContain('Consulta página 1');

    http
      .expectOne(endpoint + '/requests?page=2')
      .flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();
    expect(root.textContent).not.toContain('Consulta página 1');
    expect(root.textContent).not.toContain('A mostrar a última leitura desta página.');
    expect(root.querySelector('[role=alert]')?.textContent).toContain(
      'Não foi possível carregar os pedidos.',
    );

    clickButton('Tentar novamente');
    http.expectOne(endpoint + '/requests?page=2').flush(requestList('Consulta página 2'));
    await settle();
    expect(root.textContent).toContain('Consulta página 2');

    clickButton('Atualizar pedidos');
    http
      .expectOne(endpoint + '/requests?page=2')
      .flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();

    expect(broadcastLogout).toHaveBeenCalledTimes(1);
    expect(root.textContent).not.toContain('Consulta página 2');
    expect(root.querySelector('input#portal-email')).not.toBeNull();
    expect(root.querySelector('[role=alert]')?.textContent).toContain(
      'A sessão terminou. Peça um novo link de acesso.',
    );
  });
});
