import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import { apiInterceptor, PUBLIC_ANONYMOUS } from '../../core/auth';
import { PublicAppointmentConfirmation } from './public-appointment-confirmation';
import type { PublicAppointmentConfirmationView } from './public-appointment-confirmation.api';

describe('Confirmação pública de marcação', () => {
  const endpoint = '/api/public/appointments/confirm/exemplo%2Fa%2Bb';
  const scheduled: PublicAppointmentConfirmationView = {
    clinicName: 'Gabinete de teste',
    serviceName: 'Consulta de avaliação',
    startsAt: '2030-01-07T00:15:00Z',
    endsAt: '2030-01-07T00:45:00Z',
    timeZone: 'Atlantic/Azores',
    status: 'Scheduled',
    canConfirm: true,
    canRequestReschedule: true,
    rescheduleRequested: false,
    rescheduleRequestedAt: null,
    rescheduleRequestNote: null,
  };
  const confirmed = { ...scheduled, status: 'Confirmed' as const, canConfirm: false };
  const requested = {
    ...scheduled,
    canConfirm: false,
    canRequestReschedule: false,
    rescheduleRequested: true,
    rescheduleRequestedAt: '2030-01-04T00:10:00Z',
    rescheduleRequestNote: 'Prefiro de manhã.',
  };
  let fixture: ComponentFixture<PublicAppointmentConfirmation>;
  let http: HttpTestingController;
  let page: HTMLElement;
  const params = new BehaviorSubject(convertToParamMap({}));
  const text = (selector: string) =>
    page.querySelector(selector)?.textContent?.replace(/\s+/g, ' ').trim();
  const button = (label: string) =>
    Array.from(page.querySelectorAll('button')).find((b) => b.textContent?.trim() === label)!;
  const click = (label: string) => {
    button(label).click();
    fixture.detectChanges();
  };
  const fill = (value: string) => {
    const field = page.querySelector('textarea')!;
    field.value = value;
    field.dispatchEvent(new Event('input', { bubbles: true }));
    fixture.detectChanges();
  };

  beforeEach(() => {
    params.next(convertToParamMap({ token: 'exemplo/a+b' }));
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([apiInterceptor])),
        provideHttpClientTesting(),
        { provide: ActivatedRoute, useValue: { paramMap: params } },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(PublicAppointmentConfirmation);
    page = fixture.nativeElement;
    fixture.detectChanges();
  });

  afterEach(() => http.verify());

  function load(item = scheduled) {
    const request = http.expectOne({ method: 'GET', url: endpoint });
    expect(request.request.context.get(PUBLIC_ANONYMOUS)).toBe(true);
    expect(request.request.headers.has('X-Establishment-Id')).toBe(false);
    request.flush(item);
    fixture.detectChanges();
  }

  function post(action: 'confirm' | 'request-reschedule') {
    http.expectOne('/api/auth/csrf').flush({ token: 'csrf-test' });
    const request = http.expectOne({ method: 'POST', url: `${endpoint}/${action}` });
    expect(request.request.headers.get('X-CSRF-TOKEN')).toBe('csrf-test');
    expect(request.request.headers.get('Idempotency-Key')).toMatch(
      /^[a-f\d]{8}-[a-f\d]{4}-4[a-f\d]{3}-[89ab][a-f\d]{3}-[a-f\d]{12}$/i,
    );
    return request;
  }

  it('anuncia a leitura e apresenta apenas o resumo no dia e hora locais do gabinete', () => {
    expect(text('main h1')).toBe('A sua marcação');
    expect(text('[role="status"][aria-live="polite"]')).toContain('A carregar');
    expect(page.querySelector('button')).toBeNull();

    load();
    expect(text('main')).toContain(scheduled.clinicName);
    expect(text('main')).toContain(scheduled.serviceName);
    expect(text('time')).toContain('6 de janeiro');
    expect(text('main')).toContain('Das 23:15 às 23:45');
    expect(text('main')).toContain('Hora dos Açores');
    expect(text('gf-status')).toBe('Agendada');
    expect(text('main')).not.toContain('exemplo');
    expect(button('Confirmar presença').disabled).toBe(false);
    expect(button('Pedir remarcação').disabled).toBe(false);
  });

  it('confirma uma única vez, anuncia o resultado e admite remarcação se autorizada', () => {
    load();
    const confirm = button('Confirmar presença');
    confirm.click();
    confirm.click();
    fixture.detectChanges();
    const request = post('confirm');
    expect(request.request.body).toEqual({});
    expect(confirm.disabled).toBe(true);
    expect(confirm.getAttribute('aria-busy')).toBe('true');
    expect(button('Pedir remarcação').disabled).toBe(true);
    expect(text('[aria-live="polite"]')).toContain('A confirmar');
    request.flush({ appointment: confirmed, alreadyApplied: false });
    fixture.detectChanges();
    expect(text('gf-status')).toBe('Confirmada');
    expect(text('gf-alert [role="status"]')).toContain('Presença confirmada');
    expect(button('Confirmar presença')).toBeUndefined();
    expect(button('Pedir remarcação').disabled).toBe(false);
  });

  it('repete a mesma chave após perda de ligação e reconhece a confirmação já aplicada', () => {
    load();
    click('Confirmar presença');
    const first = post('confirm');
    first.error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(text('[role="alert"]')).toContain('ligação');
    click('Tentar novamente');
    const retry = post('confirm');
    expect(retry.request.headers.get('Idempotency-Key')).toBe(
      first.request.headers.get('Idempotency-Key'),
    );
    retry.flush({ appointment: confirmed, alreadyApplied: true });
    fixture.detectChanges();
    expect(text('gf-alert [role="status"]')).toContain('já está confirmada');
    expect(page.querySelector('[role="alert"]')).toBeNull();
  });

  it('associa o campo à descrição e ao contador e devolve o foco ao cancelar', async () => {
    load();
    click('Pedir remarcação');
    await fixture.whenStable();
    const field = page.querySelector('textarea')!;
    expect(document.activeElement).toBe(field);
    expect(field.labels![0].textContent).toContain('opcional');
    expect(field.maxLength).toBe(300);
    expect(field.getAttribute('aria-describedby')).toContain('note-count');
    expect(text('form')).toContain('não cancela');
    fill('Amanhã');
    expect(text('#note-count')).toBe('6 de 300 caracteres');
    click('Cancelar');
    await fixture.whenStable();
    expect(page.querySelector('form')).toBeNull();
    expect(document.activeElement).toBe(button('Pedir remarcação'));
    click('Pedir remarcação');
    expect(page.querySelector('textarea')!.value).toBe('');
  });

  it('envia a nota e apresenta a data local sem cancelar a marcação', () => {
    load();
    click('Pedir remarcação');
    fill('  Prefiro de manhã.  ');
    click('Enviar pedido de remarcação');
    const request = post('request-reschedule');
    expect(request.request.body).toEqual({ note: requested.rescheduleRequestNote });
    expect(page.querySelector('textarea')!.disabled).toBe(true);
    expect(button('Cancelar').disabled).toBe(true);
    expect(button('A enviar…').getAttribute('aria-busy')).toBe('true');
    request.flush({ appointment: requested, alreadyApplied: false });
    fixture.detectChanges();
    expect(text('gf-status')).toBe('Agendada');
    expect(text('gf-alert [role="status"]')).toContain('Pedido de remarcação enviado');
    expect(text('gf-alert')).toContain('vai entrar em contacto consigo');
    expect(text('gf-alert')).toContain('A marcação atual mantém-se');
    expect(text('gf-alert time')).toContain('03/01/2030');
    expect(text('gf-alert time')).toContain('23:10');
    expect(text('gf-alert')).toContain(requested.rescheduleRequestNote);
    expect(page.querySelector('form, button')).toBeNull();
  });

  it('aceita uma nota vazia e reconhece um pedido já recebido', () => {
    load();
    click('Pedir remarcação');
    fill('   ');
    click('Enviar pedido de remarcação');
    const request = post('request-reschedule');
    expect(request.request.body).toEqual({ note: null });
    request.flush({
      appointment: { ...requested, rescheduleRequestNote: null },
      alreadyApplied: true,
    });
    fixture.detectChanges();
    expect(text('gf-alert')).toContain('Já recebemos o seu pedido');
    expect(page.querySelector('button')).toBeNull();
  });

  it('bloqueia mais de 300 caracteres e muda de chave se a nota for alterada', () => {
    load();
    click('Pedir remarcação');
    fill('a'.repeat(301));
    expect(text('[role="alert"]')).toContain('300 caracteres');
    expect(page.querySelector('textarea')!.getAttribute('aria-invalid')).toBe('true');
    expect(button('Enviar pedido de remarcação').disabled).toBe(true);
    page.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    http.expectNone('/api/auth/csrf');
    fill('a'.repeat(300));
    click('Enviar pedido de remarcação');
    const first = post('request-reschedule');
    expect(first.request.body).toEqual({ note: 'a'.repeat(300) });
    first.flush(null, { status: 429, statusText: 'Too Many Requests' });
    fixture.detectChanges();
    expect(text('[role="alert"]')).toContain('Demasiadas tentativas');
    expect(page.querySelector('textarea')!.value).toHaveLength(300);
    fill('Prefiro de manhã.');
    click('Tentar novamente');
    const second = post('request-reschedule');
    expect(second.request.headers.get('Idempotency-Key')).not.toBe(
      first.request.headers.get('Idempotency-Key'),
    );
    second.flush({ appointment: requested, alreadyApplied: false });
  });

  it.each([
    { status: 404, reason: 'inválido' },
    { status: 410, reason: 'expirou' },
  ])(
    'remove os detalhes de um link indisponível ($status) na leitura e no envio',
    ({ status, reason }) => {
      http.expectOne(endpoint).flush({ detail: 'interno' }, { status, statusText: 'Error' });
      fixture.detectChanges();
      expect(text('[role="alert"]')).toContain(reason);
      expect(text('main')).not.toContain('interno');
      expect(page.querySelector('button')).toBeNull();

      params.next(convertToParamMap({ token: 'novo' }));
      http.expectOne('/api/public/appointments/confirm/novo').flush(scheduled);
      fixture.detectChanges();
      click('Confirmar presença');
      http.expectOne('/api/auth/csrf').flush({ token: 'csrf-test' });
      http
        .expectOne('/api/public/appointments/confirm/novo/confirm')
        .flush(null, { status, statusText: 'Error' });
      fixture.detectChanges();
      expect(text('[role="alert"]')).toContain(reason);
      expect(text('main')).not.toContain(scheduled.clinicName);
      expect(page.querySelector('button')).toBeNull();
    },
  );

  it('volta a ler o resumo após conflito e respeita as novas permissões', () => {
    load();
    click('Confirmar presença');
    post('confirm').flush(null, { status: 409, statusText: 'Conflict' });
    fixture.detectChanges();
    expect(text('[role="alert"]')).toContain('foi alterada');
    expect(page.querySelector('button')).toBeNull();
    load(confirmed);
    expect(text('gf-status')).toBe('Confirmada');
    expect(text('gf-alert [role="status"]')).toContain('já está confirmada');
    expect(button('Confirmar presença')).toBeUndefined();
    expect(button('Pedir remarcação').disabled).toBe(false);
  });

  it('limita a uma atualização automática em conflitos consecutivos', () => {
    for (let i = 0; i < 2; i++) {
      http.expectOne(endpoint).flush(null, { status: 409, statusText: 'Conflict' });
    }
    fixture.detectChanges();
    expect(text('[role="alert"]')).toContain('foi alterada');
    expect(button('Tentar novamente').disabled).toBe(false);
    http.expectNone(endpoint);
  });

  it('recupera de falha de ligação e do limite de pedidos apenas a pedido do cliente', () => {
    http.expectOne(endpoint).error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(text('[role="alert"]')).toContain('ligação');
    click('Tentar novamente');
    http.expectOne(endpoint).flush(null, { status: 429, statusText: 'Too Many Requests' });
    fixture.detectChanges();
    expect(text('[role="alert"]')).toContain('Aguarde');
    click('Tentar novamente');
    load(requested);
    expect(text('gf-alert [role="status"]')).toContain('Já recebemos o seu pedido');
    expect(page.querySelector('[role="alert"], button')).toBeNull();
  });

  it.each([
    { status: 'Cancelled' as const, label: 'Cancelada' },
    { status: 'Completed' as const, label: 'Concluída' },
    { status: 'NoShow' as const, label: 'Falta' },
  ])('explica o estado final $label sem oferecer ações', ({ status, label }) => {
    load({ ...scheduled, status, canConfirm: false, canRequestReschedule: false });
    expect(text('gf-status')).toBe(label);
    expect(text('gf-alert')).toContain('contacte o gabinete');
    expect(page.querySelector('form, button')).toBeNull();
  });

  it('cancela leituras e escritas anteriores e limpa a nota ao mudar de link', () => {
    const initial = http.expectOne(endpoint);
    params.next(convertToParamMap({ token: 'segundo' }));
    expect(initial.cancelled).toBe(true);
    http.expectOne('/api/public/appointments/confirm/segundo').flush(scheduled);
    fixture.detectChanges();
    click('Pedir remarcação');
    fill('Apenas à tarde.');
    click('Enviar pedido de remarcação');
    http.expectOne('/api/auth/csrf').flush({ token: 'csrf-test' });
    const pending = http.expectOne('/api/public/appointments/confirm/segundo/request-reschedule');
    params.next(convertToParamMap({ token: 'terceiro' }));
    fixture.detectChanges();
    expect(pending.cancelled).toBe(true);
    expect(text('main')).not.toContain(scheduled.clinicName);
    expect(page.querySelector('form')).toBeNull();
    http
      .expectOne('/api/public/appointments/confirm/terceiro')
      .flush({ ...scheduled, clinicName: 'Outro gabinete' });
    fixture.detectChanges();
    expect(text('main')).toContain('Outro gabinete');
    click('Pedir remarcação');
    expect(page.querySelector('textarea')!.value).toBe('');
  });
});
