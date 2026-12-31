import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Title } from '@angular/platform-browser';
import { Router, provideRouter } from '@angular/router';
import { PatientPortalEquipmentItem } from './online-booking-api';
import { PatientPortal } from './patient-portal';
import { PatientPortalSessionSync } from './patient-portal-session-sync';

describe('Área de cliente', () => {
  const endpoint = '/api/patient-portal/session/gabinete';
  const bookingPage = '/api/public/booking/gabinete';
  const publicPhone = '+351 210 000 100';
  const privacy = '/api/public/booking/gabinete/privacy';
  const packsEndpoint = '/api/public/patient-portal/gabinete/packs';
  const equipmentEndpoint = '/api/public/patient-portal/gabinete/equipment';
  const equipmentSection = 'section[aria-labelledby="portal-equipment-title"]';
  const equipmentItem: PatientPortalEquipmentItem = {
    id: 'laser',
    name: 'Laser terapêutico',
    publicDescription: 'Para exercícios de recuperação.',
    inMaintenance: false,
    imageUrl: '/api/public/booking/gabinete/equipment-images/laser',
    utilizationPercent: 22,
    demandLevel: 'low',
    periodLabel: 'Últimos 7 dias',
    services: [
      { id: 'recuperacao', name: 'Recuperação muscular', durationMinutes: 30 },
      { id: 'avaliacao', name: 'Avaliação', durationMinutes: 45 },
    ],
  };
  const sessionEmail = 'pessoa@example.invalid';
  let fixture: ComponentFixture<PatientPortal>;
  let http: HttpTestingController;
  let previousUrl: string;

  async function settle() {
    await new Promise<void>((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    for (const request of http.match(
      (candidate) =>
        candidate.method === 'GET' && /\/api\/public\/booking\/[^/]+\/home$/.test(candidate.url),
    )) {
      request.flush({ clinicName: 'Gabinete de teste', contacts: { phone: publicPhone } });
    }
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

  function flushPacks(packs: unknown[] = []) {
    http.expectOne({ method: 'GET', url: packsEndpoint }).flush(packs);
  }

  function flushEquipment(items: PatientPortalEquipmentItem[] = []) {
    const request = http.expectOne({ method: 'GET', url: equipmentEndpoint });
    expect(request.request.withCredentials).toBe(true);
    request.flush({ items, generatedAt: '2026-11-22T10:00:00Z' });
  }

  async function openAuthenticatedPortal(): Promise<HTMLElement> {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste' });
    http.expectNone(equipmentEndpoint);
    http.expectOne(endpoint).flush({ token: 'portal-csrf', contact: { email: sessionEmail } });
    await settle();
    flushPacks();
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Marcação de teste'));
    return fixture.nativeElement as HTMLElement;
  }

  beforeEach(() => {
    previousUrl = location.href;
    sessionStorage.clear();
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

  it('liga para o telefone público do estabelecimento para alterar ou cancelar um pedido próximo', async () => {
    const root = await openAuthenticatedPortal();
    flushEquipment();
    await settle();
    const line = root.querySelector('section[gfPortalRequests] gf-booking-contact-line')!;
    expect(line.textContent).toContain('Para cancelar ou alterar, contacte');
    expect(line.querySelector('a')?.textContent).toContain('Gabinete de teste');
    expect(line.querySelector('a')?.getAttribute('href')).toBe('tel:+351210000100');
  });

  it('identifica o estabelecimento pelo perfil público quando a marcação está indisponível', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush(null, { status: 404, statusText: 'Not Found' });
    http.expectOne(privacy).flush({ privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    flushPacks();
    flushEquipment();
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Marcação de teste'));
    await settle();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('gf-booking-contact-line a')?.textContent).toContain(
      'Gabinete de teste',
    );
  });

  it('mostra Terminar sessão no cabeçalho e limpa os equipamentos ao sair', async () => {
    const root = await openAuthenticatedPortal();
    const header = root.querySelector('gf-public-header header')!;
    const logout = header.querySelector<HTMLButtonElement>('button[aria-label="Terminar sessão"]')!;
    expect(logout.title).toBe('Terminar sessão');
    expect(logout.querySelector('gf-icon[name="logout"]')).not.toBeNull();
    expect(logout.textContent?.trim()).toBe('');
    expect(header.querySelector('a')?.textContent).toContain('Página inicial');
    expect(root.querySelector('main > header')?.textContent).toContain(
      'Sessão com ' + sessionEmail,
    );
    expect(root.querySelector(equipmentSection)?.textContent).toContain('A carregar equipamentos');
    flushEquipment([equipmentItem]);
    await settle();
    expect(root.querySelector(equipmentSection)?.textContent).toContain(equipmentItem.name);

    logout.click();
    fixture.detectChanges();
    expect(logout.disabled).toBe(true);
    expect(logout.getAttribute('aria-busy')).toBe('true');
    const request = http.expectOne({ method: 'POST', url: '/api/patient-portal/session/logout' });
    expect(request.request.headers.get('X-CSRF-TOKEN')).toBe('portal-csrf');
    request.flush(null, { status: 204, statusText: 'No Content' });
    await settle();
    expect(header.querySelector('button')).toBeNull();
    expect(root.textContent).not.toContain(sessionEmail);
    expect(root.querySelector(equipmentSection)).toBeNull();
    expect(root.textContent).not.toContain(equipmentItem.name);
  });

  it('apresenta fotografias, utilização, serviços e opções de marcação por equipamento', async () => {
    const root = await openAuthenticatedPortal();
    flushEquipment([
      equipmentItem,
      {
        ...equipmentItem,
        id: 'passadeira',
        name: 'Passadeira',
        imageUrl: null,
        utilizationPercent: 73,
        demandLevel: 'high',
        services: [],
      },
      {
        ...equipmentItem,
        id: 'bicicleta',
        name: 'Bicicleta',
        inMaintenance: true,
        utilizationPercent: null,
        demandLevel: 'unavailable',
      },
      {
        ...equipmentItem,
        id: 'remo',
        name: 'Remo',
        utilizationPercent: null,
        demandLevel: 'unavailable',
      },
      {
        ...equipmentItem,
        id: 'press',
        name: 'Press',
        utilizationPercent: 42,
        demandLevel: 'moderate',
        publicDescription: null,
        services: [equipmentItem.services[0]],
      },
    ]);
    await settle();

    const section = root.querySelector(equipmentSection)!;
    expect(section.querySelector('h2')?.textContent).toContain('Equipamentos do gabinete');
    expect(section.hasAttribute('gfCard')).toBe(true);
    expect(section.parentElement?.id).toBe('main');
    const [laser, treadmill, maintenance, rowing, press] = Array.from(
      section.querySelectorAll('article'),
    );
    expect(laser.querySelector('img')?.getAttribute('src')).toBe(equipmentItem.imageUrl);
    expect(laser.textContent).toContain('Disponível');
    expect(laser.querySelector('h3')?.parentElement?.nextElementSibling?.textContent).toBe(
      equipmentItem.publicDescription,
    );
    expect(laser.textContent).toContain('Taxa de utilização · Últimos 7 dias');
    expect(laser.textContent).toMatch(/22\s*%/);
    expect(laser.querySelector('[role="progressbar"]')?.getAttribute('aria-valuenow')).toBe('22');
    expect(laser.textContent).toContain('Procura baixa · Boa altura para marcar');
    const services = laser.querySelectorAll<HTMLButtonElement>('button');
    expect(services[0].textContent).toContain('Recuperação muscular · 30 min');
    expect(services[1].textContent).toContain('Avaliação · 45 min');
    const cta = laser.querySelector('a')!;
    expect(cta.textContent).toContain('Marcar com esta máquina');
    expect(new URL(cta.href).pathname).toBe('/marcar/gabinete');
    expect(new URL(cta.href).search).toBe('?conta=1&servico=recuperacao');
    expect(cta.classList.contains('bg-surface')).toBe(true);
    expect(root.querySelectorAll('main a.bg-brand-700')).toHaveLength(1);
    services[1].click();
    fixture.detectChanges();
    expect(services[1].getAttribute('aria-pressed')).toBe('true');
    expect(new URL(cta.href).search).toBe('?conta=1&servico=avaliacao');

    expect(treadmill.querySelector('gf-icon[name="sparkles"]')).not.toBeNull();
    expect(treadmill.textContent).toContain('Muito procurada');
    expect(treadmill.querySelector('.bg-warning-soft')?.textContent).toContain('Muito procurada');
    expect(treadmill.querySelector('a')).toBeNull();
    expect(maintenance.textContent).toContain('Em manutenção');
    expect(maintenance.textContent).toContain('Temporariamente indisponível');
    expect(maintenance.querySelector('a')).toBeNull();
    expect(rowing.textContent).toContain('Sem dados suficientes');
    expect(rowing.querySelector('[role="progressbar"]')).toBeNull();
    expect(press.querySelector('.bg-info-soft')?.textContent).toContain('Procura moderada');
    expect(press.querySelector('button')).toBeNull();
    expect(press.textContent).toContain('Recuperação muscular · 30 min');
    expect(press.textContent).not.toContain(equipmentItem.publicDescription);
    expect(press.querySelector('a')?.getAttribute('href')).toBe(
      '/marcar/gabinete?conta=1&servico=recuperacao',
    );
  });

  it('permite repetir uma falha transitória e oculta equipamentos indisponíveis', async () => {
    const root = await openAuthenticatedPortal();
    http.expectOne(equipmentEndpoint).flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();
    const section = root.querySelector(equipmentSection)!;
    expect(section.textContent).toContain('Não foi possível carregar os equipamentos');
    expect(root.textContent).toContain('Marcação de teste');
    section.querySelector('button')!.click();
    http.expectOne(equipmentEndpoint).flush(null, { status: 404, statusText: 'Not Found' });
    await settle();
    expect(root.querySelector(equipmentSection)).toBeNull();
  });

  it('descarta uma resposta tardia de equipamentos após logout noutro separador', async () => {
    const root = await openAuthenticatedPortal();
    const pending = http.expectOne(equipmentEndpoint);
    syncSession({ type: 'logout' });
    await settle();
    pending.flush({ items: [equipmentItem], generatedAt: '2026-11-22T10:00:00Z' });
    await settle();
    expect(root.querySelector(equipmentSection)).toBeNull();
    expect(root.textContent).not.toContain(equipmentItem.name);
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
    expect(form.closest('section[gfCard]')?.parentElement?.id).toBe('main');
    const email = form.querySelector('input')!;
    email.value = 'pessoa@example.invalid';
    email.dispatchEvent(new Event('input'));
    form.dispatchEvent(new Event('submit'));
    http.expectOne('/api/auth/csrf').flush({ token: 'anonymous' });
    await settle();
    const request = http.expectOne(endpoint + '/link');
    expect(request.request.body).toEqual({ email: 'pessoa@example.invalid' });
    expect(request.request.headers.get('X-CSRF-TOKEN')).toBe('anonymous');
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval', 'Date'] });
    try {
      request.flush(null, { status: 202, statusText: 'Accepted' });
      await settle();
      const resend = form.querySelector('button')!;
      expect(resend.disabled).toBe(true);
      expect(resend.textContent).toContain('Pedir outro link (60s)');

      await vi.advanceTimersByTimeAsync(1000);
      fixture.detectChanges();
      expect(resend.textContent).toContain('Pedir outro link (59s)');
      form.dispatchEvent(new Event('submit'));
      http.expectNone('/api/auth/csrf');
      http.expectNone(endpoint + '/link');

      await vi.advanceTimersByTimeAsync(58_000);
      fixture.detectChanges();
      expect(resend.disabled).toBe(true);
      expect(resend.textContent).toContain('Pedir outro link (1s)');
      await vi.advanceTimersByTimeAsync(1000);
      fixture.detectChanges();
      expect(resend.disabled).toBe(false);
      expect(resend.textContent?.trim()).toBe('Pedir outro link');

      resend.click();
      http.expectOne('/api/auth/csrf').flush({ token: 'anonymous' });
      await settle();
      http.expectOne(endpoint + '/link').flush(null, { status: 202, statusText: 'Accepted' });
      await settle();
      expect(resend.disabled).toBe(true);
      expect(vi.getTimerCount()).toBe(1);
      fixture.destroy();
      expect(vi.getTimerCount()).toBe(0);
    } finally {
      vi.useRealTimers();
    }
    expect(root.textContent).toContain('Consulte o email pessoa@example.invalid');
    expect(root.textContent).toContain('Se o endereço estiver errado, corrija-o no campo abaixo');
    expect(root.textContent).toContain(
      'O link é válido durante 15 minutos e só pode ser usado uma vez.',
    );
  });

  it('limpa o email e cancela a contagem de reenvio ao mudar de gabinete a meio do cooldown', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval', 'Date'] });
    try {
      fixture.detectChanges();
      http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
      http.expectOne(endpoint).flush(null, { status: 401, statusText: 'Unauthorized' });
      await settle();
      const root = fixture.nativeElement as HTMLElement;
      const form = root.querySelector('form') as HTMLFormElement;
      const email = form.querySelector('input')!;
      email.value = 'pessoa@example.invalid';
      email.dispatchEvent(new Event('input'));
      form.dispatchEvent(new Event('submit'));
      http.expectOne('/api/auth/csrf').flush({ token: 'anonymous' });
      await settle();
      http.expectOne(endpoint + '/link').flush(null, { status: 202, statusText: 'Accepted' });
      await settle();
      expect(form.querySelector('button')!.textContent).toContain('Pedir outro link (60s)');

      fixture.componentRef.setInput('slug', 'outro-gabinete');
      fixture.detectChanges();
      http.expectOne('/api/public/booking/outro-gabinete').flush({
        clinicName: 'Outro gabinete',
        privacyNotice: null,
      });
      http
        .expectOne('/api/patient-portal/session/outro-gabinete')
        .flush(null, { status: 401, statusText: 'Unauthorized' });
      await settle();

      const newForm = root.querySelector('form') as HTMLFormElement;
      const newEmail = newForm.querySelector('input') as HTMLInputElement;
      expect(newEmail.value).toBe('');
      const newResend = newForm.querySelector('button')!;
      expect(newResend.disabled).toBe(false);
      expect(newResend.textContent?.trim()).toBe('Enviar link de acesso');

      await vi.advanceTimersByTimeAsync(30_000);
      fixture.detectChanges();
      expect(newResend.textContent?.trim()).toBe('Enviar link de acesso');
      expect(vi.getTimerCount()).toBe(0);
    } finally {
      vi.useRealTimers();
    }
  });

  it('atualiza o aria-describedby do email depois de submeter um endereço inválido', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste' });
    http.expectOne(endpoint).flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();
    const root = fixture.nativeElement as HTMLElement;
    const email = root.querySelector('input#portal-email') as HTMLInputElement;
    expect(email.getAttribute('aria-describedby')).toBe('portal-access-help');

    const form = email.closest('form') as HTMLFormElement;
    email.value = 'nao-e-um-email';
    email.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle();

    expect(email.getAttribute('aria-invalid')).toBe('true');
    expect(email.getAttribute('aria-describedby')).toContain('portal-email-error');
    expect(root.querySelector('#portal-email-error')).not.toBeNull();
    http.expectNone(endpoint + '/link');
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
    flushEquipment();
    flushPacks();
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Marcação de teste'));
    await settle();
    expect(root.textContent).toContain('Marcação de teste');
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
    expect(fixture.nativeElement.textContent).toContain(
      'O link é válido durante 15 minutos e só pode ser usado uma vez.',
    );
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
    flushEquipment();
    flushPacks();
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
    http.expectOne(bookingPage).flush({
      clinicName: 'Gabinete de teste',
      services: [
        { id: 'srv-concluida', name: 'Concluída futura' },
        { id: 'srv-cancelada', name: 'Cancelada futura' },
        { id: 'srv-expirada', name: 'Pedido expirado' },
        { id: 'srv-falta', name: 'Falta futura' },
        { id: 'srv-recente', name: 'Marcação recente' },
      ],
      practitioners: [{ id: 'rui', name: 'Rui' }],
    });
    http.expectNone(privacy);
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    flushEquipment();
    flushPacks();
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
          serviceName: 'Marcação sexta',
          practitionerName: 'Ana',
          status: 'Accepted',
        },
        {
          id: 'futuro-cancelado',
          startsAt: futureCancelled,
          serviceName: 'Cancelada futura',
          practitionerName: 'Ana',
          status: 'Cancelled',
          serviceId: 'srv-cancelada',
          practitionerId: 'ana',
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
          serviceId: 'srv-falta',
        },
        {
          id: 'futuro-perto',
          startsAt: soon,
          serviceName: 'Marcação segunda',
          practitionerName: 'Ana',
          status: 'Pending',
        },
        {
          id: 'expirado',
          startsAt: olderPast,
          serviceName: 'Pedido expirado',
          practitionerName: 'Ana',
          status: 'Expired',
          serviceId: 'srv-expirada',
        },
        {
          id: 'sem-servico',
          startsAt: olderPast,
          serviceId: 'srv-arquivado',
          serviceName: 'Serviço indisponível',
          practitionerName: 'Rui',
          status: 'Completed',
        },
        {
          id: 'passado-antigo',
          startsAt: olderPast,
          serviceName: 'Marcação antiga',
          practitionerName: 'Rui',
          status: 'NoShow',
        },
        {
          id: 'passado-recente',
          startsAt: recentPast,
          serviceName: 'Marcação recente',
          serviceId: 'srv-recente',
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
    const bookingLinks = Array.from(
      root.querySelectorAll(
        'section[aria-labelledby="portal-requests-title"] a[href^="/marcar/gabinete"]',
      ),
    );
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
    expect(upcomingItems[0]).toContain('Marcação segunda');
    expect(upcomingItems[1]).toContain('Marcação sexta');

    expect(pastItems).toHaveLength(7);
    expect(pastItems[0]).toContain('Cancelada futura');
    expect(pastItems[1]).toContain('Concluída futura');
    expect(pastItems[2]).toContain('Falta futura');
    expect(pastItems[3]).toContain('Marcação recente');
    expect(pastItems[4]).toContain('Pedido expirado');
    expect(pastItems[5]).toContain('Serviço indisponível');
    expect(pastItems[6]).toContain('Marcação antiga');
    const rebookLinks = Array.from(
      root.querySelectorAll('section[aria-labelledby="portal-past-title"] li a'),
    );
    expect(rebookLinks.map((link) => link.textContent?.trim())).toEqual(
      Array(3).fill('Voltar a marcar'),
    );
    expect(rebookLinks.map((link) => link.getAttribute('href'))).toEqual([
      '/marcar/gabinete?conta=1&servico=srv-cancelada&profissional=ana',
      '/marcar/gabinete?conta=1&servico=srv-concluida&profissional=rui',
      '/marcar/gabinete?conta=1&servico=srv-expirada',
    ]);
    expect(rebookLinks.every((link) => link.classList.contains('bg-transparent'))).toBe(true);
  });
  it('mostra o estado vazio quando ainda não há pedidos, mesmo se a identidade pública falhar', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush(null, { status: 503, statusText: 'Unavailable' });
    http.expectNone(privacy);
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    flushEquipment();
    flushPacks();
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
    flushEquipment([equipmentItem]);
    flushPacks([
      {
        id: 'pack-pausado',
        packName: 'Pack em pausa',
        serviceId: 'srv',
        totalSessions: 5,
        remainingSessions: 3,
      },
    ]);
    http.expectOne(endpoint + '/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      hasMore: false,
      items: [
        {
          id: 'pedido-pausado',
          startsAt: '2026-07-10T13:00:00Z',
          serviceName: 'Avaliação em pausa',
          practitionerName: 'Ana',
          status: 'Completed',
          serviceId: 'srv',
        },
      ],
    });
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Avaliação em pausa');
    expect(root.textContent).toContain('Pack em pausa');
    expect(root.textContent).toContain(equipmentItem.name);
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
    expect(root.textContent).toContain('O aviso de privacidade está indisponível.');
  });

  it('só mostra a CTA quando a marcação pública responde 200 (incluindo deep link com página oculta)', async () => {
    fixture.detectChanges();
    const pendingBooking = http.expectOne(bookingPage);
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    flushEquipment();
    flushPacks();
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
    flushEquipment();
    flushPacks();
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Marcação anterior'));
    await settle();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Marcação anterior');

    syncSession({ type: 'changed', slug: 'outro-gabinete' });
    await settle();

    expect(root.textContent).not.toContain('Marcação anterior');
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
    flushEquipment();
    flushPacks();
    const oldRequests = http.expectOne(endpoint + '/requests?page=1');

    syncSession({ type: 'changed', slug: 'gabinete' });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    flushEquipment();
    flushPacks();
    const newRequests = http.expectOne(endpoint + '/requests?page=1');
    oldRequests.flush(requestList('Marcação anterior'));
    await settle();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('A carregar os pedidos');
    expect(root.textContent).not.toContain('Marcação anterior');

    newRequests.flush(requestList('Marcação atual'));
    await settle();
    expect(root.textContent).toContain('Marcação atual');
  });

  it('ignora uma resposta não autorizada da lista anterior com a nova sessão ativa', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    flushEquipment();
    flushPacks();
    const oldRequests = http.expectOne(endpoint + '/requests?page=1');

    syncSession({ type: 'changed' });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    flushEquipment();
    flushPacks();
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Marcação atual'));
    await settle();

    oldRequests.flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Marcação atual');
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
    flushEquipment();
    flushPacks();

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
          serviceName: 'Marcação atrasada',
          practitionerName: 'Ana Silva',
          status: 'Accepted',
        },
      ],
    });
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).not.toContain('Marcação atrasada');
    expect(root.querySelector('input#portal-email')).not.toBeNull();

    // Restore session and click "Terminar sessão" -> broadcasts portal logout only (never staff session key).
    fixture.componentInstance['session'].set('portal-csrf-2');
    fixture.detectChanges();
    const logoutBtn = root.querySelector<HTMLButtonElement>(
      'button[aria-label="Terminar sessão"]',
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
    flushEquipment();
    flushPacks();
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Marcação inicial'));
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
    expect(root.textContent).toContain('Marcação inicial');

    http
      .expectOne(endpoint + '/requests?page=1')
      .flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();

    expect(root.textContent).toContain('Marcação inicial');
    expect(root.querySelector('[role=alert]')?.textContent).toContain(
      'Não foi possível atualizar os pedidos. A mostrar a última leitura desta página.',
    );

    clickButton('Tentar novamente');
    expect(document.activeElement?.textContent).toContain('Os meus pedidos');
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Marcação atualizada'));
    await settle();

    expect(root.querySelector('[role=alert]')).toBeNull();
    expect(root.textContent).not.toContain('Marcação inicial');
    expect(root.textContent).toContain('Marcação atualizada');
    expect(root.textContent).toContain('Pedidos atualizados.');
  });

  it('nunca mostra pedidos antigos ao mudar de página ou quando a atualização devolve 401', async () => {
    const broadcastLogout = vi.spyOn(TestBed.inject(PatientPortalSessionSync), 'broadcastLogout');
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf', contact: { email: sessionEmail } });
    await settle();
    flushEquipment();
    flushPacks();
    http.expectOne(endpoint + '/requests?page=1').flush({
      ...requestList('Marcação página 1'),
      hasMore: true,
    });
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Sessão com ' + sessionEmail);
    const clickButton = (label: string) =>
      Array.from(root.querySelectorAll('button'))
        .find((button) => button.textContent?.includes(label))!
        .click();

    const pagination = root.querySelector('nav[aria-label="Páginas de pedidos"]')!;
    clickButton('Seguinte');
    fixture.detectChanges();
    expect(root.querySelector('nav[aria-label="Páginas de pedidos"]')).toBe(pagination);
    expect(pagination.textContent).toContain('Página 2');
    expect(Array.from(pagination.querySelectorAll('button'), (button) => button.disabled)).toEqual([
      true,
      true,
    ]);
    expect(root.querySelector('[role=status]')?.textContent).toContain('A carregar página 2');
    expect(root.querySelector('gf-skeleton')).not.toBeNull();
    expect(root.textContent).not.toContain('Marcação página 1');

    http
      .expectOne(endpoint + '/requests?page=2')
      .flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();
    expect(root.textContent).not.toContain('Marcação página 1');
    expect(root.textContent).not.toContain('A mostrar a última leitura desta página.');
    expect(root.querySelector('[role=alert]')?.textContent).toContain(
      'Não foi possível carregar os pedidos.',
    );

    clickButton('Tentar novamente');
    http.expectOne(endpoint + '/requests?page=2').flush(requestList('Marcação página 2'));
    await settle();
    expect(root.textContent).toContain('Marcação página 2');

    clickButton('Atualizar pedidos');
    http
      .expectOne(endpoint + '/requests?page=2')
      .flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();

    expect(broadcastLogout).toHaveBeenCalledTimes(1);
    expect(root.textContent).not.toContain(sessionEmail);
    expect(root.textContent).not.toContain('Marcação página 2');
    expect(root.querySelector('input#portal-email')).not.toBeNull();
    expect(root.querySelector('[role=alert]')?.textContent).toContain(
      'A sessão terminou. Peça um novo link de acesso.',
    );
  });

  it('destaca propostas ativas no topo de Próximas mesmo quando o horário original já passou e coloca expiradas em Anteriores', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    flushEquipment();
    flushPacks();

    const day = 24 * 60 * 60 * 1000;
    const pastOriginal = new Date(Date.now() - 2 * day).toISOString();
    const soonConfirmed = new Date(Date.now() + 1 * day).toISOString();
    const soonConfirmedEnd = new Date(Date.now() + 1 * day + 30 * 60 * 1000).toISOString();
    const laterProposed = new Date(Date.now() + 4 * day).toISOString();
    const laterProposedEnd = new Date(Date.now() + 4 * day + 30 * 60 * 1000).toISOString();
    const validDeadline = new Date(Date.now() + 2 * day).toISOString();

    http.expectOne(endpoint + '/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      hasMore: false,
      items: [
        {
          id: 'confirmada',
          startsAt: soonConfirmed,
          endsAt: soonConfirmedEnd,
          serviceName: 'Marcação confirmada',
          practitionerName: 'Ana',
          status: 'Accepted',
        },
        {
          id: 'proposta-ativa',
          startsAt: pastOriginal,
          serviceId: 'srv-1',
          serviceName: 'Avaliação proposta',
          practitionerId: 'prac-1',
          practitionerName: 'Rui',
          status: 'Proposed',
          proposalStatus: 'Proposed',
          proposalVersion: 2,
          proposedStartsAt: laterProposed,
          proposedEndsAt: laterProposedEnd,
          proposalExpiresAt: validDeadline,
        },
        {
          id: 'proposta-expirada',
          startsAt: pastOriginal,
          serviceName: 'Proposta expirada',
          practitionerName: 'Ana',
          status: 'Expired',
          proposalStatus: 'Expired',
          proposalVersion: 1,
        },
      ],
    });
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    const upcomingItems = Array.from(
      root.querySelectorAll('section[aria-labelledby="portal-upcoming-title"] li'),
    );
    const pastItems = Array.from(
      root.querySelectorAll('section[aria-labelledby="portal-past-title"] li'),
    );

    expect(upcomingItems).toHaveLength(2);
    expect(upcomingItems[0].textContent).toContain('Novo horário proposto');
    expect(upcomingItems[0].textContent).toContain('Avaliação proposta');
    expect(upcomingItems[0].textContent).toContain('Aceitar horário');
    expect(upcomingItems[1].textContent).toContain('Marcação confirmada');

    expect(pastItems).toHaveLength(1);
    expect(pastItems[0].textContent).toContain('Proposta expirada');
    expect(pastItems[0].textContent).toContain('Expirado');
    expect(pastItems[0].querySelector('button')).toBeNull();
  });

  it('retira as ações e mostra Expirado quando o prazo da proposta passa sem recarregar', async () => {
    // Date and timeouts follow the real clock until the test jumps past the deadline.
    vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'], shouldAdvanceTime: true });
    try {
      fixture.detectChanges();
      http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
      http.expectOne(endpoint).flush({ token: 'portal-csrf' });
      await settle();
      flushEquipment([equipmentItem]);
      flushPacks();
      http.expectOne(endpoint + '/requests?page=1').flush({
        timeZone: 'Europe/Lisbon',
        hasMore: false,
        items: [
          {
            id: 'proposta-a-expirar',
            startsAt: '2099-05-10T09:00:00Z',
            serviceName: 'Avaliação',
            practitionerName: 'Ana',
            status: 'Proposed',
            proposalStatus: 'Proposed',
            proposalVersion: 1,
            proposedStartsAt: '2099-05-12T10:00:00Z',
            proposedEndsAt: '2099-05-12T10:30:00Z',
            proposalExpiresAt: new Date(Date.now() + 60_000).toISOString(),
          },
        ],
      });
      await settle();

      const root = fixture.nativeElement as HTMLElement;
      expect(
        root.querySelector('section[aria-labelledby="portal-upcoming-title"]')?.textContent ?? '',
      ).toContain('Aceitar horário');

      await vi.advanceTimersByTimeAsync(61_000);
      await settle();

      // The expired proposal must move to Anteriores on its own, without any click.
      const upcoming = root.querySelector('section[aria-labelledby="portal-upcoming-title"]');
      expect(upcoming?.textContent ?? '').not.toContain('Aceitar horário');
      expect(upcoming?.textContent ?? '').not.toContain('Recusar');
      const past = root.querySelector('section[aria-labelledby="portal-past-title"]');
      expect(past?.textContent).toContain('Avaliação');
      expect(past?.textContent).toContain('Expirado');
      http.expectNone(endpoint + '/requests/proposta-a-expirar/proposal/accept');
    } finally {
      vi.useRealTimers();
    }
  });

  it('aceita proposta com proposalVersion e CSRF do portal, bloqueia duplo clique e não confirma antes de 200', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf-42' });
    await settle();
    flushEquipment();
    flushPacks();

    const futureStart = '2099-05-12T10:00:00Z';
    const futureEnd = '2099-05-12T10:30:00Z';
    http.expectOne(endpoint + '/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      hasMore: false,
      items: [
        {
          id: 'req-prop',
          startsAt: '2099-05-10T09:00:00Z',
          serviceId: 'srv-1',
          serviceName: 'Avaliação',
          practitionerId: 'prac-1',
          practitionerName: 'Ana',
          status: 'Proposed',
          proposalStatus: 'Proposed',
          proposalVersion: 3,
          proposedStartsAt: futureStart,
          proposedEndsAt: futureEnd,
          proposalExpiresAt: '2099-05-11T18:00:00Z',
        },
      ],
    });
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    const bookingLink = root.querySelector<HTMLAnchorElement>('main a[href^="/marcar/gabinete"]')!;
    expect(bookingLink.textContent).toContain('Fazer um pedido');
    expect(bookingLink.className).toContain('bg-surface');
    expect(bookingLink.className).not.toContain('bg-brand-700');

    const acceptBtn = Array.from(root.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Aceitar horário'),
    )!;
    expect(acceptBtn.className).toContain('bg-brand-700');
    acceptBtn.click();
    acceptBtn.click();
    fixture.detectChanges();

    const post = http.expectOne(endpoint + '/requests/req-prop/proposal/accept');
    expect(post.request.body).toEqual({ proposalVersion: 3 });
    expect(post.request.headers.get('X-CSRF-TOKEN')).toBe('portal-csrf-42');
    expect(document.activeElement?.textContent).toContain('Os meus pedidos');
    expect(root.textContent).toContain('A aceitar…');
    expect(root.textContent).not.toContain('Horário aceite');

    post.flush({ id: 'req-prop', status: 'Accepted' });
    await settle();
    expect(bookingLink.className).toContain('bg-surface');

    http.expectOne(endpoint + '/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      hasMore: false,
      items: [
        {
          id: 'req-prop',
          startsAt: futureStart,
          endsAt: futureEnd,
          serviceName: 'Avaliação',
          practitionerName: 'Ana',
          status: 'Accepted',
        },
      ],
    });
    await settle();

    expect(document.activeElement?.textContent).toContain('Os meus pedidos');
    expect(root.textContent).toContain('Horário aceite');
    expect(root.textContent).toContain('Aceite');
    expect(bookingLink.className).toContain('bg-brand-700');
  });

  it('não confirma falsamente se o pedido for cancelado entre o POST e a atualização dos pedidos', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({
      clinicName: 'Gabinete de teste',
      privacyNotice: null,
      services: [{ id: 'srv-1', name: 'Avaliação', durationMinutes: 30 }],
      practitioners: [{ id: 'prac-1', name: 'Ana' }],
    });
    http.expectOne(endpoint).flush({ token: 'portal-csrf-race' });
    await settle();
    flushEquipment();
    flushPacks();

    const futureStart = '2099-05-12T10:00:00Z';
    const futureEnd = '2099-05-12T10:30:00Z';
    http.expectOne(endpoint + '/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      hasMore: false,
      items: [
        {
          id: 'req-race',
          startsAt: '2099-05-10T09:00:00Z',
          serviceId: 'srv-1',
          serviceName: 'Avaliação',
          practitionerId: 'prac-1',
          practitionerName: 'Ana',
          status: 'Proposed',
          proposalStatus: 'Proposed',
          proposalVersion: 4,
          proposedStartsAt: futureStart,
          proposedEndsAt: futureEnd,
          proposalExpiresAt: '2099-05-11T18:00:00Z',
        },
      ],
    });
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    const acceptBtn = Array.from(root.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Aceitar horário'),
    )!;
    acceptBtn.click();
    fixture.detectChanges();

    http
      .expectOne(endpoint + '/requests/req-race/proposal/accept')
      .flush({ id: 'req-race', status: 'Accepted' });
    await settle();

    http.expectOne(endpoint + '/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      hasMore: false,
      items: [
        {
          id: 'req-race',
          startsAt: futureStart,
          endsAt: futureEnd,
          serviceName: 'Avaliação',
          practitionerName: 'Ana',
          status: 'Cancelled',
        },
      ],
    });
    await settle();

    expect(root.textContent).not.toContain('Horário aceite');
    expect(root.textContent).not.toContain('ficou confirmada');
    expect(root.textContent).toContain('O pedido foi cancelado');
    expect(root.textContent).toContain('Cancelado');
  });

  it('em conflito 409 atualiza os pedidos e preserva serviço e profissional para remarcar', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({
      clinicName: 'Gabinete de teste',
      privacyNotice: null,
      services: [{ id: 'srv-9', name: 'Fisioterapia', durationMinutes: 30 }],
      practitioners: [{ id: 'prac-7', name: 'Rui' }],
    });
    http.expectOne(endpoint).flush({ token: 'portal-csrf-409' });
    await settle();
    flushEquipment();
    flushPacks();

    http.expectOne(endpoint + '/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      hasMore: false,
      items: [
        {
          id: 'req-409',
          startsAt: '2099-05-10T09:00:00Z',
          serviceId: 'srv-9',
          serviceName: 'Fisioterapia',
          practitionerId: 'prac-7',
          practitionerName: 'Rui',
          status: 'Proposed',
          proposalStatus: 'Proposed',
          proposalVersion: 1,
          proposedStartsAt: '2099-05-12T10:00:00Z',
          proposedEndsAt: '2099-05-12T10:30:00Z',
          proposalExpiresAt: '2099-05-11T18:00:00Z',
        },
      ],
    });
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    const acceptBtn = Array.from(root.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Aceitar horário'),
    )!;
    acceptBtn.click();
    fixture.detectChanges();

    http
      .expectOne(endpoint + '/requests/req-409/proposal/accept')
      .flush(null, { status: 409, statusText: 'Conflict' });
    await settle();

    http.expectOne(endpoint + '/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      hasMore: false,
      items: [
        {
          id: 'req-409',
          startsAt: '2099-05-10T09:00:00Z',
          serviceName: 'Fisioterapia',
          practitionerName: 'Rui',
          status: 'Expired',
        },
      ],
    });
    await settle();

    const rebookLink = Array.from(root.querySelectorAll('a')).find((a) =>
      a.textContent?.includes('Procurar outro horário'),
    );
    expect(document.activeElement?.textContent).toContain('Os meus pedidos');
    expect(root.textContent).not.toContain('A atualizar os pedidos…');
    expect(rebookLink).toBeDefined();
    expect(rebookLink?.getAttribute('href')).toBe(
      '/marcar/gabinete?conta=1&servico=srv-9&profissional=prac-7',
    );
  });

  it('ignora resposta tardia de mutação de proposta após logout noutro separador', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf-stale' });
    await settle();
    flushEquipment();
    flushPacks();

    http.expectOne(endpoint + '/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      hasMore: false,
      items: [
        {
          id: 'req-stale',
          startsAt: '2099-05-10T09:00:00Z',
          serviceName: 'Avaliação',
          practitionerName: 'Ana',
          status: 'Proposed',
          proposalStatus: 'Proposed',
          proposalVersion: 1,
          proposedStartsAt: '2099-05-12T10:00:00Z',
          proposedEndsAt: '2099-05-12T10:30:00Z',
          proposalExpiresAt: '2099-05-11T18:00:00Z',
        },
      ],
    });
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    const declineBtn = Array.from(root.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Recusar'),
    )!;
    declineBtn.click();
    fixture.detectChanges();

    const inFlight = http.expectOne(endpoint + '/requests/req-stale/proposal/decline');
    syncSession({ type: 'logout' });
    await settle();

    inFlight.flush({ id: 'req-stale', status: 'Cancelled' });
    await settle();

    http.expectNone(endpoint + '/requests?page=1');
    expect(root.querySelector('input#portal-email')).not.toBeNull();
    expect(root.textContent).not.toContain('Proposta recusada');
  });

  it('inclui bookingResume no pedido de link quando retomar é válido', async () => {
    fixture.componentRef.setInput(
      'retomar',
      'eyJzIjoic2VydmljZSIsInAiOiJhbmEiLCJkIjoiMjA5OS0wNS0xMCIsInQiOiIyMDk5LTA1LTEwVDEwOjAwOjAwWiJ9',
    );
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({
      clinicName: 'Gabinete de teste',
      timeZone: 'Europe/Lisbon',
      services: [{ id: 'service', name: 'Avaliação inicial', durationMinutes: 30 }],
      practitioners: [{ id: 'ana', name: 'Ana' }],
    });
    http.expectOne(endpoint).flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('A concluir o seu pedido de marcação');
    expect(root.textContent).toContain('Avaliação inicial');

    const form = root.querySelector('form') as HTMLFormElement;
    const email = form.querySelector('input')!;
    email.value = 'pessoa@example.invalid';
    email.dispatchEvent(new Event('input'));
    form.dispatchEvent(new Event('submit'));
    http.expectOne('/api/auth/csrf').flush({ token: 'anonymous' });
    await settle();
    const request = http.expectOne(endpoint + '/link');
    expect(request.request.body.email).toBe('pessoa@example.invalid');
    expect(typeof request.request.body.bookingResume).toBe('string');
    expect(request.request.body.bookingResume.length).toBeLessThanOrEqual(320);
    request.flush(null, { status: 202, statusText: 'Accepted' });
    await settle();
  });

  it('lê #link com &resume=, remove o segredo do URL e conserva o resume para o pedido de link', async () => {
    history.replaceState(
      null,
      '',
      '/marcar/gabinete/conta#link=tok123&resume=eyJzIjoic2VydmljZSIsInAiOm51bGwsImQiOiIyMDk5LTA1LTEwIiwidCI6IjIwOTktMDUtMTBUMTA6MDA6MDBaIn0',
    );
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      imports: [PatientPortal],
      providers: [
        provideRouter([{ path: 'marcar/:slug', children: [] }]),
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    fixture = TestBed.createComponent(PatientPortal);
    fixture.componentRef.setInput('slug', 'gabinete');
    http = TestBed.inject(HttpTestingController);
    const router = TestBed.inject(Router);
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste' });
    await settle();
    expect(location.hash).toBe('');
    expect(location.pathname).toContain('/marcar/gabinete/conta');
    const root = fixture.nativeElement as HTMLElement;
    const enter = Array.from(root.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Entrar'),
    );
    enter!.click();
    http.expectOne('/api/auth/csrf').flush({ token: 'anonymous' });
    await settle();
    http.expectOne(endpoint + '/redeem').flush(null, { status: 204, statusText: 'No Content' });
    await settle();
    expect(router.url).toContain('/marcar/gabinete');
    expect(router.url).toContain('retomar=');
  });

  it('após restauro de sessão com retomar válido, devolve à marcação pela rota fixa', async () => {
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      imports: [PatientPortal],
      providers: [
        provideRouter([{ path: 'marcar/:slug', children: [] }]),
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    fixture = TestBed.createComponent(PatientPortal);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.componentRef.setInput(
      'retomar',
      'eyJzIjoic2VydmljZSIsInAiOiJhbmEiLCJkIjoiMjA5OS0wNS0xMCIsInQiOiIyMDk5LTA1LTEwVDEwOjAwOjAwWiJ9',
    );
    http = TestBed.inject(HttpTestingController);
    const router = TestBed.inject(Router);
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste' });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    expect(router.url).toContain('/marcar/gabinete');
    expect(router.url).toContain('retomar=');
    http.expectNone(endpoint + '/requests?page=1');
  });

  it('oferece calendário só em pedidos aceite futuros, com dados neutros e contexto acessível', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    flushEquipment();
    flushPacks();
    const day = 24 * 60 * 60 * 1000;
    const future = new Date(Date.now() + 2 * day).toISOString();
    const futureEnd = new Date(Date.now() + 2 * day + 45 * 60 * 1000).toISOString();
    const past = new Date(Date.now() - day).toISOString();
    http.expectOne(endpoint + '/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      hasMore: false,
      items: [
        {
          id: 'futuro-aceite',
          startsAt: future,
          endsAt: futureEnd,
          serviceName: 'Serviço clínico secreto',
          practitionerName: 'Ana',
          status: 'Accepted',
        },
        {
          id: 'futuro-pendente',
          startsAt: future,
          serviceName: 'Pendente',
          practitionerName: 'Ana',
          status: 'Pending',
        },
        {
          id: 'futuro-proposto',
          startsAt: future,
          serviceName: 'Proposto',
          practitionerName: 'Ana',
          status: 'Proposed',
          proposalStatus: 'Proposed',
          proposalVersion: 1,
          proposedStartsAt: future,
          proposedEndsAt: futureEnd,
          proposalExpiresAt: new Date(Date.now() + 3 * day).toISOString(),
        },
        {
          id: 'futuro-cancelado',
          startsAt: future,
          serviceName: 'Cancelado',
          practitionerName: 'Ana',
          status: 'Cancelled',
        },
        {
          id: 'futuro-concluido',
          startsAt: future,
          serviceName: 'Concluído',
          practitionerName: 'Ana',
          status: 'Completed',
        },
        {
          id: 'futuro-noshow',
          startsAt: future,
          serviceName: 'Falta',
          practitionerName: 'Ana',
          status: 'NoShow',
        },
        {
          id: 'futuro-expirado',
          startsAt: future,
          serviceName: 'Expirado',
          practitionerName: 'Ana',
          status: 'Expired',
        },
        {
          id: 'passado-aceite',
          startsAt: past,
          serviceName: 'Passada',
          practitionerName: 'Ana',
          status: 'Accepted',
        },
      ],
    });
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    const upcoming = root.querySelector('section[aria-labelledby="portal-upcoming-title"]')!;
    const pastSection = root.querySelector('section[aria-labelledby="portal-past-title"]')!;
    // The status is read together with the service, before the actions, in both lists.
    const headings = (scope: ParentNode) =>
      Array.from(scope.querySelectorAll('[data-request-heading]')).map((heading) =>
        heading.textContent?.replace(/\s+/g, ' ').trim(),
      );
    expect(headings(upcoming).length).toBeGreaterThan(0);
    expect(headings(pastSection)).toContain('Cancelado Cancelado');
    const calendarButtons = (scope: ParentNode) =>
      Array.from(scope.querySelectorAll('button')).filter((button) =>
        button.textContent?.includes('Adicionar ao calendário'),
      );
    const googleLinks = (scope: ParentNode) =>
      Array.from(scope.querySelectorAll('a')).filter((link) =>
        link.textContent?.includes('Google Calendar'),
      );

    expect(calendarButtons(upcoming)).toHaveLength(1);
    expect(googleLinks(upcoming)).toHaveLength(1);
    expect(calendarButtons(pastSection)).toHaveLength(0);
    expect(googleLinks(pastSection)).toHaveLength(0);

    const button = calendarButtons(upcoming)[0];
    const link = googleLinks(upcoming)[0];
    expect(link.getAttribute('target')).toBe('_blank');
    expect(link.getAttribute('rel')).toContain('noopener');
    const href = link.getAttribute('href')!;
    expect(href).toContain('https://calendar.google.com/calendar/render');
    const params = new URL(href).searchParams;
    expect(params.get('text')).toBe('Marcação — Gabinete de teste');
    expect(params.get('ctz')).toBeNull();
    expect(params.get('details')).toContain('Profissional: Ana');
    expect(params.get('details')).toContain('Área de cliente:');
    expect(params.get('details')).not.toContain('Serviço clínico secreto');

    const linkText = link.textContent?.replace(/\s+/g, ' ').trim() ?? '';
    expect(linkText).toContain(' (abre numa nova janela)');
    expect(linkText).toMatch(/Google Calendar — .+ \(abre numa nova janela\)/);

    const buttonText = button.textContent?.replace(/\s+/g, ' ').trim() ?? '';
    expect(buttonText).toMatch(/Adicionar ao calendário \(\.ics\) — .+/);
    expect(buttonText).not.toContain('Serviço clínico secreto');

    const temporalContext = linkText.match(/Google Calendar — (.+) \(abre numa nova janela\)/)?.[1];
    expect(temporalContext).toBeTruthy();
    expect(buttonText).toContain(`— ${temporalContext}`);
  });

  it('descarrega um .ics sem dados clínicos nem contactos e difere revogação', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    flushEquipment();
    flushPacks();
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Terapia secreta'));
    await settle();

    vi.useFakeTimers();
    const createObjectURL = vi.fn<(blob: Blob) => string>(() => 'blob:fake');
    const revokeObjectURL = vi.fn();
    vi.stubGlobal('URL', { ...URL, createObjectURL, revokeObjectURL });
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    try {
      const root = fixture.nativeElement as HTMLElement;
      const button = Array.from(root.querySelectorAll('button')).find((entry) =>
        entry.textContent?.includes('Adicionar ao calendário'),
      )!;
      button.click();
      expect(createObjectURL).toHaveBeenCalledOnce();
      const blob = createObjectURL.mock.calls[0][0];
      expect(blob.type).toBe('text/calendar;charset=utf-8');
      const ics = (await blob.text()).replace(/\r\n /g, '');
      expect(ics).toContain('SUMMARY:Marcação — Gabinete de teste');
      expect(ics).toContain('UID:pedido-sintetico@gabineteflow');
      expect(ics).toContain('Área de cliente:');
      expect(ics).not.toContain('Terapia secreta');
      expect(ics).not.toContain('pessoa@');
      expect(revokeObjectURL).not.toHaveBeenCalled();
      vi.advanceTimersByTime(1000);
      expect(revokeObjectURL).toHaveBeenCalledWith('blob:fake');
      expect(revokeObjectURL).toHaveBeenCalledOnce();
    } finally {
      click.mockRestore();
      vi.unstubAllGlobals();
      vi.useRealTimers();
    }
  });

  it('define o título do documento com o nome do gabinete', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();
    expect(TestBed.inject(Title).getTitle()).toBe('Área de cliente · Gabinete de teste');
  });

  it('avisa quando não é possível gerar o ficheiro de calendário', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();

    fixture.componentInstance['downloadCalendarEvent']({
      id: 'pedido-invalido',
      startsAt: 'data-invalida',
    });
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain(
      'Não foi possível gerar o ficheiro de calendário. Tente novamente.',
    );
  });

  it('avisa quando o download do .ics falha durante a preparação', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();

    const createObjectURL = vi.fn(() => {
      throw new Error('blob indisponível');
    });
    vi.stubGlobal('URL', { ...URL, createObjectURL });
    try {
      fixture.componentInstance['downloadCalendarEvent']({
        id: 'pedido-download',
        startsAt: '2099-05-10T10:00:00Z',
        endsAt: '2099-05-10T10:30:00Z',
      });
      fixture.detectChanges();
      expect(fixture.nativeElement.textContent).toContain(
        'Não foi possível descarregar o ficheiro de calendário. Tente novamente.',
      );
    } finally {
      vi.unstubAllGlobals();
    }
  });

  it('apaga o rascunho de marcação ao terminar a sessão', async () => {
    const draftKey = 'gabineteflow.booking-draft.gabinete';
    sessionStorage.setItem(
      draftKey,
      JSON.stringify({
        step: 1,
        serviceId: 'service',
        practitionerId: null,
        date: '2026-11-22',
        chosen: null,
      }),
    );
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    flushEquipment();
    flushPacks();
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Marcação de teste'));
    await settle();

    const logoutBtn = (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>(
      'button[aria-label="Terminar sessão"]',
    )!;
    logoutBtn.click();
    http
      .expectOne('/api/patient-portal/session/logout')
      .flush(null, { status: 204, statusText: 'No Content' });
    await settle();

    expect(sessionStorage.getItem(draftKey)).toBeNull();
  });

  it('mostra os packs de sessões com saldo, validade, aviso de expiração e atalho de marcação', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Marcação'));
    flushEquipment();
    const root = fixture.nativeElement as HTMLElement;
    const section = root.querySelector<HTMLElement>(
      'section[aria-labelledby="portal-packs-title"]',
    )!;
    expect(section.querySelector('gf-skeleton')).not.toBeNull();
    expect(section.querySelector('[role="status"]')?.textContent).toContain('A carregar');
    http.expectOne(packsEndpoint).flush([
      {
        id: 'pack-fisio',
        packName: 'Pack de fisioterapia',
        serviceId: 'srv-fisio',
        serviceName: 'Fisioterapia',
        totalSessions: 10,
        remainingSessions: 4,
        expiresAt: '2027-01-15T12:00:00Z',
        expiringSoon: true,
      },
      {
        id: 'pack-massagem',
        packName: 'Pack de massagem',
        serviceId: null,
        serviceName: null,
        totalSessions: 5,
        remainingSessions: 1,
        expiresAt: null,
        expiringSoon: false,
      },
    ]);
    await settle();

    expect(section.querySelector('gf-skeleton')).toBeNull();
    expect(section.parentElement?.id).toBe('main');
    const progress = Array.from(section.querySelectorAll<HTMLElement>('[role="progressbar"]'));
    expect(
      progress.map((bar) => [
        bar.getAttribute('aria-valuenow'),
        bar.getAttribute('aria-valuemax'),
        bar.firstElementChild?.getAttribute('style'),
      ]),
    ).toEqual([
      ['4', '10', 'width: 40%;'],
      ['1', '5', 'width: 20%;'],
    ]);
    expect(progress[0].getAttribute('aria-label')).toContain('Pack de fisioterapia');
    expect(progress[0].firstElementChild?.classList.contains('bg-warning')).toBe(true);
    expect(section.textContent).toContain('Os meus packs de sessões');
    expect(section.textContent).toContain('Pack de fisioterapia');
    expect(section.textContent).toContain('Fisioterapia');
    expect(section.textContent).toContain('4 de 10 sessões disponíveis');
    expect(section.textContent).toContain('1 de 5 sessões disponível');
    expect(section.textContent).toContain('Expira em breve');
    expect(section.textContent).toContain('Válido até');
    expect(section.textContent).toContain('15 de janeiro');
    const links = Array.from(section.querySelectorAll('a')) as HTMLAnchorElement[];
    expect(links).toHaveLength(2);
    expect(links[0].getAttribute('href')).toBe('/marcar/gabinete?conta=1&servico=srv-fisio');
    expect(links[0].textContent).toContain('Marcar próxima sessão');
    expect(links[1].getAttribute('href')).toBe('/marcar/gabinete?conta=1');
    expect(links[1].textContent).toContain('Marcar próxima sessão');
  });

  it('oculta as secções de packs e equipamentos quando estão vazias', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Marcação'));
    flushEquipment();
    flushPacks([]);
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('section[aria-labelledby="portal-packs-title"]')).toBeNull();
    expect(root.textContent).not.toContain('Os meus packs de sessões');
    expect(root.querySelector(equipmentSection)).toBeNull();
  });

  it('avisa sem bloquear quando os packs falham e permite tentar novamente', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Marcação visível'));
    flushEquipment();
    http.expectOne(packsEndpoint).flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Marcação visível');
    let section = root.querySelector<HTMLElement>('section[aria-labelledby="portal-packs-title"]')!;
    expect(section.textContent).toContain('Não foi possível carregar os seus packs de sessões');

    const retry = Array.from(section.querySelectorAll('button')).find((button) =>
      button.textContent?.includes('Tentar novamente'),
    )!;
    retry.click();
    await settle();
    http.expectOne(packsEndpoint).flush([
      {
        id: 'pack-1',
        packName: 'Pack de teste',
        serviceId: 'srv-1',
        serviceName: 'Marcação',
        totalSessions: 3,
        remainingSessions: 2,
        expiresAt: null,
        expiringSoon: false,
      },
    ]);
    await settle();

    section = root.querySelector<HTMLElement>('section[aria-labelledby="portal-packs-title"]')!;
    expect(section.textContent).toContain('Pack de teste');
    expect(section.textContent).toContain('2 de 3 sessões disponíveis');
    expect(root.textContent).toContain('Marcação visível');
  });

  it('limpa os packs ao terminar a sessão', async () => {
    fixture.detectChanges();
    http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await settle();
    http.expectOne(endpoint + '/requests?page=1').flush(requestList('Marcação'));
    flushEquipment();
    http.expectOne(packsEndpoint).flush([
      {
        id: 'pack-1',
        packName: 'Pack a limpar',
        serviceId: null,
        serviceName: null,
        totalSessions: 2,
        remainingSessions: 2,
        expiresAt: null,
        expiringSoon: false,
      },
    ]);
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('section[aria-labelledby="portal-packs-title"]')).not.toBeNull();

    const logoutBtn = root.querySelector<HTMLButtonElement>(
      'button[aria-label="Terminar sessão"]',
    )!;
    logoutBtn.click();
    http
      .expectOne('/api/patient-portal/session/logout')
      .flush(null, { status: 204, statusText: 'No Content' });
    await settle();

    expect(root.querySelector('section[aria-labelledby="portal-packs-title"]')).toBeNull();
    expect(root.querySelector('input#portal-email')).not.toBeNull();
  });

  describe('pré-ficha clínica', () => {
    const day = 24 * 60 * 60 * 1000;
    const preIntakeUrl = (id: string) => `${endpoint}/requests/${id}/pre-intake`;

    function upcomingItem(overrides: Record<string, unknown> = {}) {
      return {
        id: 'consulta-futura',
        startsAt: new Date(Date.now() + 2 * day).toISOString(),
        endsAt: new Date(Date.now() + 2 * day + 30 * 60 * 1000).toISOString(),
        serviceName: 'Avaliação',
        practitionerName: 'Ana',
        status: 'Accepted',
        preIntakeStatus: 'None',
        ...overrides,
      };
    }

    function preIntakeView(overrides: Record<string, unknown> = {}) {
      return {
        appointmentId: 'consulta-futura',
        status: 'Submitted',
        mainReason: 'Motivo de teste',
        allergiesOrContraindications: null,
        currentMedicationOrConditions: null,
        additionalNotes: null,
        consentAcceptedAtUtc: '2026-01-01T00:00:00Z',
        consentVersion: 'pre-intake-art9-v1',
        consentRevokedAtUtc: null,
        updatedAtUtc: '2026-01-01T00:00:00Z',
        version: 1,
        canEdit: true,
        canRevoke: true,
        ...overrides,
      };
    }

    async function openPortal(
      items: unknown[],
      options: { hasMore?: boolean; preIntakeEnabled?: boolean } = {},
    ) {
      fixture.detectChanges();
      http.expectOne(bookingPage).flush({ clinicName: 'Gabinete de teste', privacyNotice: null });
      http.expectOne(endpoint).flush({ token: 'portal-csrf' });
      await settle();
      flushEquipment();
      flushPacks();
      http.expectOne(endpoint + '/requests?page=1').flush({
        timeZone: 'Europe/Lisbon',
        hasMore: options.hasMore ?? false,
        preIntakeEnabled: options.preIntakeEnabled ?? true,
        items,
      });
      await settle();
    }

    function clickButton(root: HTMLElement, label: string) {
      return Array.from(root.querySelectorAll('button')).find((button) =>
        button.textContent?.includes(label),
      ) as HTMLButtonElement;
    }

    function panel(root: HTMLElement) {
      return root.querySelector('section[aria-labelledby="pre-intake-title"]') as HTMLElement;
    }

    function preIntakeForm(root: HTMLElement) {
      return panel(root).querySelector('form') as HTMLFormElement;
    }

    function fillControl(control: HTMLTextAreaElement | HTMLInputElement, value: string) {
      control.value = value;
      control.dispatchEvent(new Event('input'));
    }

    it('mostra Sem pedidos próximos quando só há histórico', async () => {
      await openPortal([
        upcomingItem({
          startsAt: new Date(Date.now() - 2 * day).toISOString(),
          endsAt: new Date(Date.now() - day).toISOString(),
        }),
      ]);
      const root = fixture.nativeElement as HTMLElement;
      expect(root.querySelector('section[gfPortalRequests] gf-empty-state')?.textContent).toContain(
        'Sem pedidos próximos',
      );
      expect(root.querySelector('#portal-past-title')).not.toBeNull();
    });

    it('pede confirmação ao fechar uma pré-ficha com respostas por guardar', async () => {
      await openPortal([upcomingItem()]);
      const root = fixture.nativeElement as HTMLElement;
      clickButton(root, 'Preencher pré-ficha').click();
      fixture.detectChanges();
      http
        .expectOne(preIntakeUrl('consulta-futura'))
        .flush(null, { status: 204, statusText: 'No Content' });
      await settle();
      const answer = preIntakeForm(root).querySelector('textarea')!;
      fillControl(answer, 'Resposta fictícia por guardar');
      clickButton(panel(root), 'Fechar').click();
      fixture.detectChanges();
      expect(panel(root).querySelector('dialog')?.textContent).toContain(
        'Descartar respostas por guardar?',
      );
      clickButton(panel(root), 'Voltar à pré-ficha').click();
      fixture.detectChanges();
      expect(answer.value).toBe('Resposta fictícia por guardar');
      clickButton(panel(root), 'Fechar').click();
      fixture.detectChanges();
      clickButton(panel(root), 'Descartar e fechar').click();
      fixture.detectChanges();
      expect(panel(root)).toBeNull();
    });

    it('conserva respostas em memória e pede um novo link quando guardar devolve 401', async () => {
      await openPortal([upcomingItem()]);
      const root = fixture.nativeElement as HTMLElement;
      clickButton(root, 'Preencher pré-ficha').click();
      fixture.detectChanges();
      http
        .expectOne(preIntakeUrl('consulta-futura'))
        .flush(null, { status: 204, statusText: 'No Content' });
      await settle();
      const form = preIntakeForm(root);
      const answer = 'Resposta fictícia mantida em memória';
      fillControl(form.querySelector('textarea')!, answer);
      form.querySelector<HTMLInputElement>('input[type=checkbox]')!.click();
      form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
      http
        .expectOne({ method: 'PUT', url: preIntakeUrl('consulta-futura') })
        .flush(null, { status: 401, statusText: 'Unauthorized' });
      await settle();
      expect(root.querySelector('[role="alert"]')?.textContent).toContain(
        'A sessão terminou. Peça um novo link',
      );
      expect(preIntakeForm(root).querySelector('textarea')?.value).toBe(answer);
      expect(preIntakeForm(root).querySelector('textarea')?.readOnly).toBe(true);
      expect(preIntakeForm(root).querySelector('button[type="submit"]')).toBeNull();
      for (const storage of [sessionStorage, localStorage]) {
        const values = Array.from({ length: storage.length }, (_, index) =>
          storage.getItem(storage.key(index)!),
        );
        expect(values.join(' ')).not.toContain(answer);
      }
    });

    it('cria a pré-ficha com consentimento, versão 0 e confirmação de sucesso', async () => {
      await openPortal([upcomingItem()]);
      const root = fixture.nativeElement as HTMLElement;
      clickButton(root, 'Preencher pré-ficha').click();
      fixture.detectChanges();
      http.expectOne(preIntakeUrl('consulta-futura')).flush(null, {
        status: 204,
        statusText: 'No Content',
      });
      await settle();

      const form = preIntakeForm(root);
      expect(form).not.toBeNull();
      const textareas = form.querySelectorAll('textarea');
      fillControl(textareas[0] as HTMLTextAreaElement, '  Dor no joelho  ');
      fillControl(textareas[1] as HTMLTextAreaElement, 'Penicilina');
      const consent = form.querySelector('input[type=checkbox]') as HTMLInputElement;
      consent.click();
      fixture.detectChanges();
      form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
      await settle();

      const put = http.expectOne({ method: 'PUT', url: preIntakeUrl('consulta-futura') });
      expect(put.request.body).toEqual({
        mainReason: 'Dor no joelho',
        allergiesOrContraindications: 'Penicilina',
        currentMedicationOrConditions: null,
        additionalNotes: null,
        consentAccepted: true,
        version: 0,
      });
      expect(put.request.headers.get('X-CSRF-TOKEN')).toBe('portal-csrf');
      put.flush(preIntakeView({ version: 2 }));
      await settle();

      expect(root.textContent).toContain('Pré-ficha guardada.');
      expect(root.textContent).toContain('Pré-ficha preenchida');
      expect(document.activeElement?.textContent).toContain('Pré-ficha antes da marcação');
    });

    it('bloqueia a gravação sem motivo válido e sem consentimento', async () => {
      await openPortal([upcomingItem()]);
      const root = fixture.nativeElement as HTMLElement;
      clickButton(root, 'Preencher pré-ficha').click();
      fixture.detectChanges();
      http.expectOne(preIntakeUrl('consulta-futura')).flush(null, {
        status: 204,
        statusText: 'No Content',
      });
      await settle();

      const form = preIntakeForm(root);
      const textareas = form.querySelectorAll('textarea');
      const consent = form.querySelector('input[type=checkbox]') as HTMLInputElement;
      consent.click();
      fixture.detectChanges();

      fillControl(textareas[0] as HTMLTextAreaElement, '   ');
      form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
      await settle();
      expect(
        http.match(
          (request) => request.method === 'PUT' && request.url === preIntakeUrl('consulta-futura'),
        ),
      ).toEqual([]);
      expect(root.textContent).toContain('Verifique o campo «motivo principal» antes de guardar.');

      fillControl(textareas[0] as HTMLTextAreaElement, 'Motivo válido');
      consent.click();
      fixture.detectChanges();
      form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
      await settle();
      expect(
        http.match(
          (request) => request.method === 'PUT' && request.url === preIntakeUrl('consulta-futura'),
        ),
      ).toEqual([]);
      expect(root.textContent).toContain('Verifique o campo «consentimento» antes de guardar.');
    });

    it('edita uma pré-ficha submetida com a versão atual', async () => {
      await openPortal([upcomingItem({ preIntakeStatus: 'Submitted' })]);
      const root = fixture.nativeElement as HTMLElement;
      clickButton(root, 'Ver ou editar pré-ficha').click();
      fixture.detectChanges();
      http
        .expectOne(preIntakeUrl('consulta-futura'))
        .flush(preIntakeView({ version: 3, mainReason: 'Motivo existente' }));
      await settle();

      const form = preIntakeForm(root);
      const textareas = form.querySelectorAll('textarea');
      expect((textareas[0] as HTMLTextAreaElement).value).toBe('Motivo existente');
      expect((form.querySelector('input[type=checkbox]') as HTMLInputElement).checked).toBe(true);

      fillControl(textareas[0] as HTMLTextAreaElement, 'Motivo atualizado');
      form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
      await settle();

      const put = http.expectOne({ method: 'PUT', url: preIntakeUrl('consulta-futura') });
      expect(put.request.body).toEqual(
        expect.objectContaining({ mainReason: 'Motivo atualizado', version: 3 }),
      );
      put.flush(preIntakeView({ version: 4, mainReason: 'Motivo atualizado' }));
      await settle();
      expect(root.textContent).toContain('Pré-ficha guardada.');
      expect(root.textContent).toContain('Atualizar pré-ficha');
    });

    it('ao receber 412 mostra erro e permite recarregar a pré-ficha', async () => {
      await openPortal([upcomingItem()]);
      const root = fixture.nativeElement as HTMLElement;
      clickButton(root, 'Preencher pré-ficha').click();
      fixture.detectChanges();
      http.expectOne(preIntakeUrl('consulta-futura')).flush(null, {
        status: 204,
        statusText: 'No Content',
      });
      await settle();

      const form = preIntakeForm(root);
      fillControl(form.querySelectorAll('textarea')[0] as HTMLTextAreaElement, 'Motivo');
      (form.querySelector('input[type=checkbox]') as HTMLInputElement).click();
      fixture.detectChanges();
      form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
      await settle();
      http
        .expectOne({ method: 'PUT', url: preIntakeUrl('consulta-futura') })
        .flush(null, { status: 412, statusText: 'Precondition Failed' });
      await settle();

      expect(root.textContent).toContain('alterada noutro local');
      clickButton(root, 'Recarregar').click();
      fixture.detectChanges();
      http
        .expectOne(preIntakeUrl('consulta-futura'))
        .flush(preIntakeView({ mainReason: 'Motivo recarregado' }));
      await settle();
      expect(
        (preIntakeForm(root).querySelectorAll('textarea')[0] as HTMLTextAreaElement).value,
      ).toBe('Motivo recarregado');
    });

    it('trata 409 e 429 ao guardar e 409, 429 e sucesso ao revogar', async () => {
      await openPortal([upcomingItem({ preIntakeStatus: 'Submitted' })]);
      const root = fixture.nativeElement as HTMLElement;
      clickButton(root, 'Ver ou editar pré-ficha').click();
      fixture.detectChanges();
      http.expectOne(preIntakeUrl('consulta-futura')).flush(preIntakeView({ version: 5 }));
      await settle();

      const form = preIntakeForm(root);
      form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
      await settle();
      http
        .expectOne({ method: 'PUT', url: preIntakeUrl('consulta-futura') })
        .flush(null, { status: 409, statusText: 'Conflict' });
      await settle();
      expect(root.textContent).toContain('a pré-ficha já não pode ser alterada');

      form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
      await settle();
      http
        .expectOne({ method: 'PUT', url: preIntakeUrl('consulta-futura') })
        .flush(null, { status: 429, statusText: 'Too Many Requests' });
      await settle();
      expect(root.textContent).toContain('Aguarde um minuto');

      clickButton(root, 'Retirar consentimento e limpar pré-ficha').click();
      fixture.detectChanges();
      expect(root.textContent).toContain('limpa de forma permanente');
      clickButton(root, 'Confirmar limpeza').click();
      fixture.detectChanges();
      await settle();
      const revoke = http.expectOne({
        method: 'POST',
        url: preIntakeUrl('consulta-futura') + '/revoke',
      });
      expect(revoke.request.body).toEqual({ version: 5 });
      revoke.flush(null, { status: 409, statusText: 'Conflict' });
      await settle();
      expect(root.textContent).toContain('Não foi possível retirar o consentimento');

      clickButton(root, 'Retirar consentimento e limpar pré-ficha').click();
      fixture.detectChanges();
      clickButton(root, 'Confirmar limpeza').click();
      fixture.detectChanges();
      await settle();
      http
        .expectOne({ method: 'POST', url: preIntakeUrl('consulta-futura') + '/revoke' })
        .flush(null, { status: 429, statusText: 'Too Many Requests' });
      await settle();
      expect(root.textContent).toContain('Aguarde um minuto');

      clickButton(root, 'Retirar consentimento e limpar pré-ficha').click();
      fixture.detectChanges();
      clickButton(root, 'Confirmar limpeza').click();
      fixture.detectChanges();
      await settle();
      http
        .expectOne({ method: 'POST', url: preIntakeUrl('consulta-futura') + '/revoke' })
        .flush(preIntakeView({ status: 'Revoked', version: 6, canRevoke: false, canEdit: false }));
      await settle();
      expect(root.textContent).toContain('Consentimento retirado e pré-ficha limpa.');
    });

    it('não abre o formulário quando o GET da pré-ficha falha e permite tentar novamente', async () => {
      await openPortal([upcomingItem()]);
      const root = fixture.nativeElement as HTMLElement;
      clickButton(root, 'Preencher pré-ficha').click();
      fixture.detectChanges();
      http
        .expectOne(preIntakeUrl('consulta-futura'))
        .flush(null, { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(panel(root).querySelector('form')).toBeNull();
      expect(panel(root).querySelector('textarea')).toBeNull();
      expect(root.textContent).toContain('Não foi possível carregar a pré-ficha');
      clickButton(root, 'Tentar novamente').click();
      fixture.detectChanges();
      http.expectOne(preIntakeUrl('consulta-futura')).flush(null, {
        status: 204,
        statusText: 'No Content',
      });
      await settle();
      expect(preIntakeForm(root)).not.toBeNull();
    });

    it('mostra a pré-ficha submetida em só-leitura numa marcação passada e revoga com confirmação inline', async () => {
      const confirmSpy = vi.fn(() => false);
      vi.stubGlobal('confirm', confirmSpy);
      try {
        await openPortal([
          upcomingItem({
            id: 'consulta-passada',
            startsAt: new Date(Date.now() - day).toISOString(),
            status: 'Completed',
            preIntakeStatus: 'Submitted',
          }),
        ]);
        const root = fixture.nativeElement as HTMLElement;
        const trigger = clickButton(root, 'Ver pré-ficha');
        expect(trigger).toBeDefined();
        expect(root.textContent).not.toContain('Ver ou editar pré-ficha');
        trigger.click();
        fixture.detectChanges();
        http.expectOne(preIntakeUrl('consulta-passada')).flush(
          preIntakeView({
            appointmentId: 'consulta-passada',
            version: 2,
            mainReason: 'Dor crónica de teste',
            allergiesOrContraindications: 'Penicilina',
            additionalNotes: 'Nota fictícia',
            canEdit: false,
            canRevoke: true,
          }),
        );
        await settle();

        const section = panel(root);
        expect(section.textContent).toContain('Avaliação');
        expect(section.textContent).toContain('Dor crónica de teste');
        expect(section.textContent).toContain('Penicilina');
        expect(section.textContent).toContain('Nota fictícia');
        expect(section.querySelector('textarea')).toBeNull();
        expect(section.querySelector('form')).toBeNull();

        clickButton(root, 'Retirar consentimento e limpar pré-ficha').click();
        fixture.detectChanges();
        expect(root.textContent).toContain('limpa de forma permanente');
        expect(
          http.match(
            (request) =>
              request.method === 'POST' &&
              request.url === preIntakeUrl('consulta-passada') + '/revoke',
          ),
        ).toEqual([]);

        clickButton(root, 'Cancelar').click();
        fixture.detectChanges();
        expect(root.textContent).not.toContain('Confirmar limpeza');

        clickButton(root, 'Retirar consentimento e limpar pré-ficha').click();
        fixture.detectChanges();
        clickButton(root, 'Confirmar limpeza').click();
        fixture.detectChanges();
        await settle();
        const revoke = http.expectOne({
          method: 'POST',
          url: preIntakeUrl('consulta-passada') + '/revoke',
        });
        expect(revoke.request.body).toEqual({ version: 2 });
        expect(revoke.request.headers.get('X-CSRF-TOKEN')).toBe('portal-csrf');
        revoke.flush(
          preIntakeView({
            appointmentId: 'consulta-passada',
            status: 'Revoked',
            mainReason: null,
            version: 3,
            canEdit: false,
            canRevoke: false,
          }),
        );
        await settle();

        expect(root.textContent).toContain('Consentimento retirado e pré-ficha limpa.');
        expect(
          root.textContent!.split('Consentimento retirado e pré-ficha limpa.').length - 1,
        ).toBe(1);
        expect(confirmSpy).not.toHaveBeenCalled();
      } finally {
        vi.unstubAllGlobals();
      }
    });

    it('fecha o painel da pré-ficha ao mudar de página', async () => {
      await openPortal(
        [upcomingItem(), upcomingItem({ id: 'consulta-concluida', status: 'Completed' })],
        { hasMore: true },
      );
      const root = fixture.nativeElement as HTMLElement;
      clickButton(root, 'Preencher pré-ficha').click();
      fixture.detectChanges();
      http.expectOne(preIntakeUrl('consulta-futura')).flush(null, {
        status: 204,
        statusText: 'No Content',
      });
      await settle();
      const main = root.querySelector('main')!;
      const editor = panel(root)!;
      const requests = main.querySelector('section[aria-labelledby="portal-requests-title"]')!;
      const history = main.querySelector('section[aria-labelledby="portal-past-title"]')!;
      const pages = main.querySelector('nav[aria-label="Páginas de pedidos"]')!;
      for (const card of [requests, editor, history]) {
        expect(card.hasAttribute('gfCard')).toBe(true);
        expect(card.parentElement).toBe(main);
      }
      expect(requests.nextElementSibling).toBe(editor);
      expect(editor.nextElementSibling).toBe(history);
      expect(history.nextElementSibling).toBe(pages);
      expect(main.querySelectorAll('.bg-brand-700')).toHaveLength(1);

      clickButton(root, 'Seguinte').click();
      fixture.detectChanges();
      expect(panel(root)).toBeNull();
      http.expectOne(endpoint + '/requests?page=2').flush({
        timeZone: 'Europe/Lisbon',
        hasMore: false,
        items: [],
      });
      await settle();
    });
  });
});
