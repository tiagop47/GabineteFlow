import { HttpErrorResponse, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { DEFAULT_HTTP_READ_TIMEOUT_MS, httpReadTimeoutInterceptor } from '../../core/http-timeout';
import { Appointment, TodayExpiringPacks, TodayView, User } from '../../core/models';
import { Today } from './today';
import { By } from '@angular/platform-browser';
import { AppointmentDetail } from '../agenda/appointment-detail';
import { Communications } from '../communications/communications';

const reception: User = {
  id: 'reception',
  name: 'Sofia Marques',
  roles: ['Reception'],
  clinicId: 'clinic',
  clinicName: 'Gabinete',
  timeZone: 'Europe/Lisbon',
  activeModules: ['Core', 'OnlineBooking'],
  capabilities: [
    'Agenda.ReadTeam',
    'Appointments.Manage',
    'Patients.Manage',
    'Finance.Read',
    'Slots.Search',
  ],
};

const practitioner: User = {
  ...reception,
  id: 'practitioner',
  name: 'Ana',
  roles: ['Practitioner'],
  practitionerId: 'ana',
  activeModules: ['Core'],
  capabilities: ['Agenda.ReadOwn'],
};

it('abre o separador de histórico de Comunicações e carrega os registos ao receber tab=logs', () => {
  TestBed.configureTestingModule({
    imports: [Communications],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      {
        provide: ActivatedRoute,
        useValue: { queryParamMap: of(convertToParamMap({ tab: 'logs' })) },
      },
      {
        provide: Session,
        useValue: {
          hasModule: () => true,
          isAdmin: () => true,
          timeZone: () => 'Europe/Lisbon',
          contextEpoch: () => 0,
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(Communications);
  fixture.detectChanges();

  const html = fixture.nativeElement as HTMLElement;
  expect(html.querySelector('button[aria-current="page"]')?.textContent).toContain(
    'Histórico de envios',
  );
  const http = TestBed.inject(HttpTestingController);
  expect(http.expectOne('/api/communications/logs').request.method).toBe('GET');
});

function appointment(
  id: string,
  patient: string,
  status: Appointment['status'],
  startsAt: string,
  endsAt: string,
): Appointment & { attendance: NonNullable<Appointment['attendance']> } {
  return {
    id,
    patientId: 'patient',
    patientName: patient,
    serviceId: 'service',
    serviceName: 'Marcação',
    practitionerId: 'ana',
    practitionerName: 'Ana',
    startsAt,
    endsAt,
    status,
    version: 1,
    attendance: 'Expected',
  };
}

const day: TodayView = {
  date: '2026-11-07',
  timeZone: 'Europe/Lisbon',
  now: '2026-11-07T10:00:00Z',
  agenda: {
    total: 3,
    pendingConfirmation: 1,
    confirmed: 1,
    completed: 0,
    remaining: 2,
    appointments: [
      appointment('a1', 'Maria Silva', 'Scheduled', '2026-11-07T11:00:00Z', '2026-11-07T11:30:00Z'),
      appointment('a2', 'João Costa', 'Confirmed', '2026-11-07T13:00:00Z', '2026-11-07T13:30:00Z'),
      appointment('a3', 'Rita Lopes', 'Cancelled', '2026-11-07T15:00:00Z', '2026-11-07T15:30:00Z'),
    ],
  },
  attention: [
    { kind: 'online-requests', count: 2 },
    { kind: 'appointments-to-confirm', count: 1 },
    { kind: 'communication-problems', count: 3 },
    { kind: 'xd-contacts', count: 1 },
    { kind: 'cash-not-open', count: 1 },
  ],
};

describe('Hoje', () => {
  const api = { today: vi.fn(), appointment: vi.fn() };

  beforeEach(() => {
    vi.clearAllMocks();
    api.today.mockReturnValue(of(day));
    TestBed.configureTestingModule({
      imports: [Today],
      providers: [provideRouter([]), { provide: ClinicApi, useValue: api }],
    });
    TestBed.inject(Session).establishmentId.set(null);
  });

  async function start(user: User) {
    TestBed.inject(Session).user.set(user);
    const fixture = TestBed.createComponent(Today);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  it('abre o detalhe ao tocar numa linha, atualiza após alteração e limpa ao trocar gabinete', async () => {
    api.appointment.mockReturnValue(new Subject());
    const fixture = await start(reception);
    const row = fixture.nativeElement.querySelector('ol button') as HTMLButtonElement;
    expect(row.textContent).toContain('Maria Silva');
    row.click();
    fixture.detectChanges();
    const detail = fixture.debugElement.query(By.directive(AppointmentDetail))
      .componentInstance as AppointmentDetail;
    expect(detail.id()).toBe('a1');
    detail.changed.emit();
    expect(api.today).toHaveBeenCalledTimes(2);
    detail.closed.emit();
    fixture.detectChanges();
    expect(fixture.debugElement.query(By.directive(AppointmentDetail))).toBeNull();
    row.click();
    fixture.detectChanges();
    TestBed.inject(Session).establishmentId.set('other');
    fixture.detectChanges();
    expect(fixture.debugElement.query(By.directive(AppointmentDetail))).toBeNull();
    vi.restoreAllMocks();
  });

  it('volta a ler A seguir após alterações no detalhe durante uma atualização', async () => {
    api.appointment.mockReturnValue(new Subject());
    const fixture = await start(reception);
    const refreshing = new Subject<TodayView>();
    api.today.mockReturnValueOnce(refreshing).mockReturnValueOnce(
      of({
        ...day,
        agenda: { ...day.agenda, appointments: day.agenda.appointments.slice(1) },
      }),
    );
    const root = fixture.nativeElement as HTMLElement;
    Array.from(root.querySelectorAll('button'))
      .find((button) => button.textContent?.trim() === 'Atualizar')!
      .click();
    root.querySelector<HTMLButtonElement>('ol button')!.click();
    fixture.detectChanges();
    const detail = fixture.debugElement.query(By.directive(AppointmentDetail))
      .componentInstance as AppointmentDetail;
    detail.changed.emit();
    detail.changed.emit();
    detail.closed.emit();
    fixture.detectChanges();
    expect(root.querySelector('ol')?.textContent).toContain('Maria Silva');

    refreshing.next(day);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(root.querySelector('ol')?.textContent).toContain('João Costa');
    expect(root.querySelector('ol')?.textContent).not.toContain('Maria Silva');
  });

  it('resume o dia e leva cada aviso ao ecrã que o resolve', async () => {
    const fixture = await start(reception);
    const html = fixture.nativeElement as HTMLElement;
    const text = html.textContent ?? '';

    expect(api.today).toHaveBeenCalledTimes(1);
    expect(html.querySelector('h1')?.textContent?.trim()).toBe('Hoje');
    expect(text).toContain('Marcações hoje');
    expect(text).toContain('2 pedidos por aceitar');
    expect(text).toContain('Contactos por confirmar no XD');
    expect(text).toContain('A caixa de hoje ainda não foi aberta');
    // Reception has no communications capability even when the module is licensed.
    expect(text).not.toContain('Mensagens por resolver');

    const routes = Array.from(html.querySelectorAll('a')).map((a) => a.getAttribute('href'));
    expect(routes).toEqual(expect.arrayContaining(['/agenda', '/pacientes', '/caixa']));

    expect(text).toContain('Maria Silva');
    expect(text).toContain('João Costa');
    // Cancelled appointments never reach "A seguir".
    expect(text).not.toContain('Rita Lopes');
  });

  it('abre as marcações por confirmar da data do resumo e o histórico de mensagens', async () => {
    const fixture = await start({
      ...reception,
      roles: ['Admin'],
      activeModules: ['Core', 'OnlineBooking', 'Communications'],
      capabilities: [...(reception.capabilities ?? []), 'Communications.Manage'],
    });
    const html = fixture.nativeElement as HTMLElement;
    const links = Array.from(html.querySelectorAll('a'));
    const urlFor = (text: string) =>
      new URL(links.find((link) => link.textContent?.includes(text))!.href);
    const agenda = urlFor('Confirmar na agenda');
    expect(agenda.searchParams.get('date')).toBe(day.date);
    expect(agenda.searchParams.get('view')).toBe('list');
    expect(agenda.searchParams.get('status')).toBe('unconfirmed');
    expect(urlFor('Abrir comunicações').searchParams.get('tab')).toBe('logs');
  });

  it('mostra a data no cabeçalho sem interpretar o título do profissional', async () => {
    const fixture = await start({ ...practitioner, name: 'Dr. Rui Tavares' });
    const header = (fixture.nativeElement as HTMLElement).querySelector('gf-page-header')!;
    expect(header.textContent).toContain('Sábado, 7 de novembro');
    expect(header.textContent).not.toContain('Dr.');
  });

  it('identifica cancelamentos e faltas usando todas as marcações do resumo', async () => {
    api.today.mockReturnValue(
      of({
        ...day,
        agenda: {
          ...day.agenda,
          total: 4,
          appointments: [
            ...day.agenda.appointments,
            { ...day.agenda.appointments[0], id: 'a4', status: 'NoShow' },
          ],
        },
      }),
    );
    const fixture = await start(reception);
    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text).toMatch(/Cancelamentos\s*1/);
    expect(text).toMatch(/Faltas\s*1/);
  });

  it('não mostra ao funcionário avisos de caixa, contactos ou mensagens', async () => {
    const fixture = await start(practitioner);
    const text = fixture.nativeElement.textContent ?? '';

    expect(text).toContain('Marcações por confirmar');
    expect(text).not.toContain('Caixa por abrir');
    expect(text).not.toContain('Contactos por confirmar no XD');
    expect(text).not.toContain('Mensagens por resolver');
    expect(text).toContain('Está a ver apenas a sua agenda.');
  });

  it('sem perfil associado explica a ação necessária e não pede o dia', async () => {
    const fixture = await start({
      ...practitioner,
      practitionerId: null,
      staffProfileRequired: true,
      capabilities: [],
    });

    expect(api.today).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('Peça ao líder');
  });

  it('exclui marcações concluídas de A seguir mesmo que a hora de fim ainda seja futura', async () => {
    api.today.mockReturnValue(
      of({
        ...day,
        agenda: {
          ...day.agenda,
          appointments: [
            appointment(
              'done',
              'Cliente concluído',
              'Completed',
              '2026-11-07T09:30:00Z',
              '2026-11-07T11:00:00Z',
            ),
            ...day.agenda.appointments,
          ],
        },
      }),
    );
    const fixture = await start(reception);
    expect(fixture.nativeElement.textContent).not.toContain('Cliente concluído');
    expect(fixture.nativeElement.textContent).toContain('Maria Silva');
  });

  it('reserva a faixa de atualização durante a carga inicial sem recriar o botão', () => {
    const pending = new Subject<TodayView>();
    api.today.mockReturnValueOnce(pending);
    TestBed.inject(Session).user.set(reception);
    const fixture = TestBed.createComponent(Today);
    fixture.detectChanges();

    const html = fixture.nativeElement as HTMLElement;
    const refresh = Array.from(html.querySelectorAll('button')).find((item) =>
      item.textContent?.toLowerCase().includes('atualizar'),
    );
    expect(refresh).toBeDefined();
    // aria-disabled keeps the action focusable while the read is in flight.
    expect(refresh!.getAttribute('aria-disabled')).toBe('true');
    expect((refresh as HTMLButtonElement).disabled).toBe(false);
    // Stable geometry: fixed-height status line and fixed-width action.
    expect(refresh!.className).toContain('w-32');
    const status = html.querySelector('p.min-h-10');
    expect(status).not.toBeNull();
    expect(status!.querySelector('gf-skeleton')).not.toBeNull();
    expect(html.querySelector('gf-skeleton')).not.toBeNull();

    pending.next(day);
    fixture.detectChanges();
    const loaded = Array.from(html.querySelectorAll('button')).find((item) =>
      item.textContent?.includes('Atualizar'),
    );
    expect(loaded).toBe(refresh);
    expect(loaded!.getAttribute('aria-disabled')).not.toBe('true');
    expect(html.querySelector('#today-summary-title')).toBeNull();
  });

  it('mostra o erro e permite tentar outra vez', async () => {
    api.today.mockReturnValueOnce(throwError(() => new Error('rede')));
    const fixture = TestBed.createComponent(Today);
    TestBed.inject(Session).user.set(reception);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const html = fixture.nativeElement as HTMLElement;
    expect(html.textContent).toContain('Não foi possível concluir a ação. Tente novamente.');

    Array.from(html.querySelectorAll('button'))
      .find((button) => button.textContent?.includes('Tentar novamente'))!
      .click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.today).toHaveBeenCalledTimes(2);
    expect(html.textContent).toContain('Marcações hoje');
  });

  it('mantém o foco em Atualizar enquanto a leitura está pendente', async () => {
    const fixture = await start(reception);
    const html = fixture.nativeElement as HTMLElement;
    const refresh = Array.from(html.querySelectorAll('button')).find((item) =>
      item.textContent?.includes('Atualizar'),
    ) as HTMLButtonElement;
    refresh.focus();
    const pending = new Subject<TodayView>();
    api.today.mockReturnValueOnce(pending);
    refresh.click();
    fixture.detectChanges();

    expect(document.activeElement).toBe(refresh);
    expect(refresh.disabled).toBe(false);
    expect(refresh.getAttribute('aria-disabled')).toBe('true');

    pending.next(day);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(document.activeElement).toBe(refresh);
  });

  it('mantém «Tentar novamente» na página e focável durante a nova tentativa', async () => {
    api.today.mockReturnValueOnce(throwError(() => new Error('rede')));
    TestBed.inject(Session).user.set(reception);
    const fixture = TestBed.createComponent(Today);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const html = fixture.nativeElement as HTMLElement;
    const retry = Array.from(html.querySelectorAll('button')).find((item) =>
      item.textContent?.includes('Tentar novamente'),
    ) as HTMLButtonElement;
    retry.focus();
    const pending = new Subject<TodayView>();
    api.today.mockReturnValueOnce(pending);
    retry.click();
    fixture.detectChanges();

    expect(retry.isConnected).toBe(true);
    expect(document.activeElement).toBe(retry);
    expect(retry.getAttribute('aria-disabled')).toBe('true');
    // Busy state is visible and no second update strip/button appears above the error.
    expect(retry.textContent).toContain('A tentar…');
    expect(retry.className).toContain('aria-disabled:opacity-50');
    expect(html.querySelector('gf-skeleton')).toBeNull();
    expect(
      Array.from(html.querySelectorAll('button')).some((item) =>
        item.textContent?.toLowerCase().includes('atualizar'),
      ),
    ).toBe(false);

    pending.next(day);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(html.textContent).toContain('Marcações hoje');
  });
});

describe('Hoje — atualização controlada', () => {
  const api = { today: vi.fn(), appointment: () => new Subject<Appointment>() };
  let fixture: ComponentFixture<Today>;
  let visibility: 'visible' | 'hidden';

  beforeEach(() => {
    vi.useFakeTimers({
      toFake: ['setInterval', 'clearInterval', 'setTimeout', 'clearTimeout', 'Date', 'performance'],
    });
    vi.setSystemTime(new Date('2030-01-01T00:00:00Z'));
    visibility = 'visible';
    vi.spyOn(document, 'visibilityState', 'get').mockImplementation(() => visibility);
    api.today.mockReset().mockReturnValue(of(day));
    TestBed.configureTestingModule({
      imports: [Today],
      providers: [provideRouter([]), { provide: ClinicApi, useValue: api }],
    });
    TestBed.inject(Session).establishmentId.set(null);
    TestBed.inject(Session).user.set(reception);
  });

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
    vi.useRealTimers();
  });

  async function render() {
    fixture ??= TestBed.createComponent(Today);
    fixture.detectChanges();
    await Promise.resolve();
    fixture.detectChanges();
  }

  function button(label: string) {
    return Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button')).find(
      (item) => item.textContent?.includes(label),
    );
  }

  it('atualiza a cada 60 segundos e recupera quando um pedido fica pendente', async () => {
    fixture = TestBed.createComponent(Today);
    await render();
    vi.advanceTimersByTime(59_000);
    expect(api.today).toHaveBeenCalledTimes(1);
    vi.advanceTimersByTime(1_000);
    await render();
    expect(api.today).toHaveBeenCalledTimes(2);

    const pending = new Subject<TodayView>();
    api.today.mockReturnValue(pending);
    button('Atualizar')!.click();
    await render();
    expect(fixture.nativeElement.textContent).toContain('Maria Silva');
    expect(fixture.nativeElement.querySelector('gf-skeleton')).toBeNull();

    // Um pedido que excede o limite HTTP liberta-se e a ação volta.
    pending.error(new HttpErrorResponse({ status: 408, error: { code: 'RequestTimeout' } }));
    await render();
    expect(fixture.nativeElement.textContent).toContain('Não foi possível atualizar');
    expect(fixture.nativeElement.textContent).toContain('Maria Silva');
    const refresh = button('Atualizar')!;
    expect(refresh.getAttribute('aria-disabled')).not.toBe('true');

    api.today.mockReturnValue(of(day));
    refresh.click();
    await render();
    expect(api.today).toHaveBeenCalledTimes(4);
    expect(fixture.nativeElement.textContent).not.toContain('Não foi possível atualizar');

    // A leitura periódica continua e o pedido pode ser cancelado ao destruir.
    const stuck = new Subject<TodayView>();
    api.today.mockReturnValue(stuck);
    vi.advanceTimersByTime(60_000);
    await render();
    expect(api.today).toHaveBeenCalledTimes(5);
    expect(stuck.observed).toBe(true);
    fixture.destroy();
    expect(stuck.observed).toBe(false);
    vi.advanceTimersByTime(120_000);
    expect(api.today).toHaveBeenCalledTimes(5);
  });

  it('não repete o temporizador com o detalhe aberto e atualiza ao fechar após 60 s', async () => {
    fixture = TestBed.createComponent(Today);
    await render();
    (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>('ol button')!.click();
    await render();
    const detail = fixture.debugElement.query(By.directive(AppointmentDetail))
      .componentInstance as AppointmentDetail;
    const clockUpdates = vi.spyOn(fixture.componentInstance['now'], 'set');

    vi.advanceTimersByTime(65_000);
    expect(clockUpdates.mock.calls.length).toBeLessThanOrEqual(1);
    expect(api.today).toHaveBeenCalledTimes(1);

    detail.closed.emit();
    expect(api.today).toHaveBeenCalledTimes(2);
    vi.advanceTimersByTime(60_000);
    expect(api.today).toHaveBeenCalledTimes(3);
  });

  it('suspende as tentativas durante um pedido que atravessa a meia-noite', async () => {
    const pending = new Subject<TodayView>();
    api.today.mockReturnValueOnce(of({ ...day, now: '2026-11-07T23:59:59Z' }));
    api.today.mockReturnValueOnce(pending);
    fixture = TestBed.createComponent(Today);
    await render();
    button('Atualizar')!.click();
    const clockUpdates = vi.spyOn(fixture.componentInstance['now'], 'set');

    vi.advanceTimersByTime(65_000);
    expect(clockUpdates).toHaveBeenCalledTimes(1);
    expect(fixture.componentInstance['previousDay']()).toBe(true);
    expect(api.today).toHaveBeenCalledTimes(2);

    pending.error(new HttpErrorResponse({ status: 503 }));
    vi.advanceTimersByTime(1_000);
    expect(api.today).toHaveBeenCalledTimes(3);
  });

  it('suspende leituras ocultas e atualiza ao regressar', async () => {
    fixture = TestBed.createComponent(Today);
    await render();
    visibility = 'hidden';
    document.dispatchEvent(new Event('visibilitychange'));
    vi.advanceTimersByTime(180_000);
    expect(api.today).toHaveBeenCalledTimes(1);
    visibility = 'visible';
    document.dispatchEvent(new Event('visibilitychange'));
    await render();
    expect(api.today).toHaveBeenCalledTimes(2);
  });

  it('não pede na abertura oculta e remove listener e timer ao destruir', async () => {
    visibility = 'hidden';
    fixture = TestBed.createComponent(Today);
    await render();
    expect(api.today).not.toHaveBeenCalled();
    visibility = 'visible';
    document.dispatchEvent(new Event('visibilitychange'));
    await render();
    expect(api.today).toHaveBeenCalledTimes(1);
    fixture.destroy();
    document.dispatchEvent(new Event('visibilitychange'));
    vi.advanceTimersByTime(60_000);
    expect(api.today).toHaveBeenCalledTimes(1);
  });

  it('não sobrepõe um pedido em curso ao voltar à página visível', async () => {
    const pending = new Subject<TodayView>();
    api.today.mockReturnValue(pending);
    fixture = TestBed.createComponent(Today);
    await render();
    visibility = 'hidden';
    document.dispatchEvent(new Event('visibilitychange'));
    // Menos que o limite do pedido: a leitura continua pendente ao regressar.
    vi.advanceTimersByTime(10_000);
    visibility = 'visible';
    document.dispatchEvent(new Event('visibilitychange'));
    expect(api.today).toHaveBeenCalledTimes(1);
    pending.next(day);
    await render();
    expect(pending.observed).toBe(false);
    expect(fixture.nativeElement.textContent).toContain('Maria Silva');
  });

  it('conserva resumo datado em falha transitória e permite recuperar', async () => {
    fixture = TestBed.createComponent(Today);
    await render();
    api.today.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    vi.advanceTimersByTime(60_000);
    await render();
    const text = fixture.nativeElement.textContent;
    expect(text).toContain('Maria Silva');
    expect(text).toContain('Atualizado às');
    expect(text).toContain('10:00');
    expect(text).toContain('Não foi possível atualizar');
    api.today.mockReturnValue(of(day));
    button('Atualizar')!.click();
    await render();
    expect(fixture.nativeElement.textContent).not.toContain('Não foi possível atualizar');
  });

  it.each([401, 403, 404])('remove dados após recusa HTTP %s', async (status) => {
    fixture = TestBed.createComponent(Today);
    await render();
    api.today.mockReturnValue(throwError(() => new HttpErrorResponse({ status })));
    vi.advanceTimersByTime(60_000);
    await render();
    expect(fixture.nativeElement.textContent).not.toContain('Maria Silva');
    expect(button('Tentar novamente')).toBeDefined();
    expect(fixture.componentInstance['timer']).toBeUndefined();
    vi.advanceTimersByTime(125_000);
    expect(api.today).toHaveBeenCalledTimes(2);

    api.today.mockReturnValue(of(day));
    button('Tentar novamente')!.click();
    expect(api.today).toHaveBeenCalledTimes(3);
    vi.advanceTimersByTime(60_000);
    expect(api.today).toHaveBeenCalledTimes(4);
  });

  it('aguarda o intervalo normal de atualização se a hora do servidor for inválida', async () => {
    api.today.mockReturnValueOnce(of({ ...day, now: 'inválido' }));
    fixture = TestBed.createComponent(Today);
    await render();
    expect(button('Tentar novamente')).toBeDefined();
    vi.advanceTimersByTime(59_999);
    expect(api.today).toHaveBeenCalledTimes(1);
    vi.advanceTimersByTime(1);
    expect(api.today).toHaveBeenCalledTimes(2);
    expect(fixture.componentInstance['data']()).toEqual(day);
  });

  it('cancela pedido antigo ao mudar gabinete e não aceita a resposta tardia', async () => {
    const old = new Subject<TodayView>();
    api.today.mockReturnValueOnce(old);
    fixture = TestBed.createComponent(Today);
    await render();
    TestBed.inject(Session).establishmentId.set('other');
    await render();
    expect(old.observed).toBe(false);
    old.next(day);
    await render();
    expect(fixture.nativeElement.textContent).not.toContain('Maria Silva');
    TestBed.inject(Session).user.set({ ...reception, clinicId: 'other' });
    await render();
    expect(api.today).toHaveBeenCalledTimes(2);
  });

  it('apaga resumo ao terminar sessão e não pede sem perfil', async () => {
    fixture = TestBed.createComponent(Today);
    await render();
    TestBed.inject(Session).user.set(null);
    await render();
    expect(fixture.nativeElement.textContent).not.toContain('Maria Silva');
    TestBed.inject(Session).user.set({ ...practitioner, staffProfileRequired: true });
    await render();
    vi.advanceTimersByTime(120_000);
    expect(api.today).toHaveBeenCalledTimes(1);
  });

  it('cancela respostas de uma sessão anterior mesmo no mesmo gabinete', async () => {
    const old = new Subject<TodayView>();
    api.today.mockReturnValueOnce(old);
    fixture = TestBed.createComponent(Today);
    await render();
    api.today.mockReturnValue(of({ ...day, agenda: { ...day.agenda, appointments: [] } }));
    TestBed.inject(Session).user.set(practitioner);
    await render();
    expect(old.observed).toBe(false);
    old.next(day);
    await render();
    expect(fixture.nativeElement.textContent).not.toContain('Maria Silva');
    expect(api.today).toHaveBeenCalledTimes(2);
  });

  it('renova o dia local e as contagens apenas com uma nova resposta do servidor', async () => {
    api.today.mockReturnValueOnce(of({ ...day, now: '2026-11-07T23:59:59Z' }));
    fixture = TestBed.createComponent(Today);
    await render();
    api.today.mockReturnValue(
      of({
        ...day,
        date: '2026-11-08',
        now: '2026-11-08T00:00:00Z',
        agenda: { ...day.agenda, total: 42, remaining: 42 },
      }),
    );
    vi.advanceTimersByTime(1000);
    await render();
    expect(api.today).toHaveBeenCalledTimes(2);
    expect(fixture.componentInstance['data']()?.date).toBe('2026-11-08');
    expect(fixture.componentInstance['data']()?.agenda.remaining).toBe(42);
    expect(fixture.nativeElement.textContent).not.toContain('O dia mudou');
    expect(fixture.nativeElement.textContent).toContain('Atualizado às');
  });

  it('identifica a hora prevista em curso sem afirmar que o cliente está em atendimento', async () => {
    api.today.mockReturnValue(of({ ...day, now: '2026-11-07T10:59:59Z' }));
    fixture = TestBed.createComponent(Today);
    await render();
    expect(fixture.nativeElement.textContent).not.toContain('Hora prevista em curso');
    api.today.mockReturnValue(throwError(() => new Error('offline')));
    vi.advanceTimersByTime(1_000);
    await render();
    expect(fixture.nativeElement.textContent).toContain('Hora prevista em curso');
    vi.advanceTimersByTime(30 * 60_000);
    await render();
    expect(fixture.nativeElement.textContent).not.toContain('Maria Silva');
    expect(fixture.componentInstance['data']()?.agenda.remaining).toBe(2);
  });

  it('mostra chegada e atendimento da Agenda em vez de hora prevista quando o cliente já chegou', async () => {
    const arrived = {
      ...appointment(
        'a',
        'Cliente Chegou',
        'Confirmed',
        '2026-11-07T10:00:00Z',
        '2026-11-07T10:30:00Z',
      ),
      attendance: 'Arrived' as const,
    };
    const inService = {
      ...appointment(
        'b',
        'Cliente Atendido',
        'Confirmed',
        '2026-11-07T10:00:00Z',
        '2026-11-07T10:30:00Z',
      ),
      attendance: 'InService' as const,
    };
    api.today.mockReturnValue(
      of({
        ...day,
        now: '2026-11-07T10:15:00Z',
        agenda: { ...day.agenda, appointments: [arrived, inService] },
      }),
    );
    fixture = TestBed.createComponent(Today);
    await render();
    const rows = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll<HTMLElement>('li'),
    );
    const rowOf = (name: string) => rows.find((row) => row.textContent?.includes(name))!;
    expect(rowOf('Cliente Chegou').textContent).toContain('Na receção · Chegou');
    expect(rowOf('Cliente Chegou').textContent).not.toContain('Em atendimento');
    expect(rowOf('Cliente Atendido').textContent).toContain('Em atendimento');
    expect(rowOf('Cliente Atendido').textContent).not.toContain('Na receção');
    expect(fixture.nativeElement.textContent).not.toContain('Hora prevista em curso');
  });

  it('só indica hora prevista em curso para marcações ainda esperadas', async () => {
    api.today.mockReturnValue(of({ ...day, now: '2026-11-07T10:15:00Z' }));
    fixture = TestBed.createComponent(Today);
    await render();
    const inProgress = (status: Appointment['status']) =>
      fixture.componentInstance['isScheduledNow'](
        appointment(
          'x',
          'Cliente sintético',
          status,
          '2026-11-07T10:00:00Z',
          '2026-11-07T10:30:00Z',
        ),
      );
    expect(inProgress('Scheduled')).toBe(true);
    expect(inProgress('Confirmed')).toBe(true);
    expect(inProgress('Completed')).toBe(false);
    expect(inProgress('Cancelled')).toBe(false);
    expect(inProgress('NoShow')).toBe(false);
  });

  it('atravessa a mudança de hora usando o instante do servidor, não o relógio civil do navegador', async () => {
    api.today.mockReturnValue(
      of({
        ...day,
        date: '2026-10-25',
        now: '2026-10-25T00:59:59Z',
        agenda: {
          ...day.agenda,
          appointments: [
            appointment(
              'dst',
              'Cliente sintético',
              'Confirmed',
              '2026-10-25T01:00:00Z',
              '2026-10-25T01:30:00Z',
            ),
          ],
        },
      }),
    );
    fixture = TestBed.createComponent(Today);
    await render();
    vi.setSystemTime(new Date('2040-12-31T23:59:59Z'));
    vi.advanceTimersByTime(1000);
    await render();
    expect(fixture.nativeElement.textContent).toContain('Hora prevista em curso');
    expect(fixture.nativeElement.textContent).toContain('01:00');
    expect(fixture.nativeElement.textContent).not.toContain('O dia mudou');
    expect(api.today).toHaveBeenCalledTimes(1);
  });

  it.each([
    ['Europe/Lisbon', '2026-07-07T22:59:59Z'],
    ['Atlantic/Azores', '2026-07-07T23:59:59Z'],
  ])('renova à meia-noite em %s e identifica o dia antigo se falhar', async (timeZone, now) => {
    api.today.mockReturnValueOnce(of({ ...day, date: '2026-07-07', timeZone, now }));
    fixture = TestBed.createComponent(Today);
    await render();
    api.today.mockReturnValue(throwError(() => new Error('offline')));
    vi.advanceTimersByTime(1_000);
    await render();
    expect(api.today).toHaveBeenCalledTimes(2);
    expect(fixture.nativeElement.textContent).toContain('O dia mudou');
    expect(fixture.nativeElement.textContent).toContain('07/07/2026');
    expect(fixture.nativeElement.textContent).not.toContain('Marcações hoje');
  });

  it('mantém o aviso de dia mudado quando uma resposta de ontem chega atrasada', async () => {
    api.today.mockReturnValueOnce(
      of({ ...day, date: '2026-07-07', timeZone: 'Europe/Lisbon', now: '2026-07-07T22:59:59Z' }),
    );
    fixture = TestBed.createComponent(Today);
    await render();

    // Atualização manual iniciada às 23:59:59 locais; a meia-noite passa antes da resposta.
    const pending = new Subject<TodayView>();
    api.today.mockReturnValueOnce(pending);
    button('Atualizar')!.click();
    await render();
    vi.advanceTimersByTime(2_000);
    await render();
    expect(fixture.nativeElement.textContent).toContain('O dia mudou');

    pending.next({
      ...day,
      date: '2026-07-07',
      timeZone: 'Europe/Lisbon',
      now: '2026-07-07T22:59:59Z',
    });
    await render();
    const text = fixture.nativeElement.textContent ?? '';
    expect(text).toContain('O dia mudou');
    expect(text).toContain('Contagens de');
    expect(text).not.toContain('Marcações hoje');

    // A leitura seguinte já pede o novo dia.
    api.today.mockReturnValue(
      of({ ...day, date: '2026-07-08', timeZone: 'Europe/Lisbon', now: '2026-07-08T00:00:00Z' }),
    );
    vi.advanceTimersByTime(1_000);
    await render();
    expect(api.today).toHaveBeenCalledTimes(3);
    expect(fixture.nativeElement.textContent).not.toContain('O dia mudou');
    expect(fixture.nativeElement.textContent).toContain('Marcações hoje');
  });

  it('espacia as novas tentativas quando o servidor continua no dia anterior', async () => {
    // Relógio do servidor atrasado na meia-noite: cada resposta traz ainda a data antiga.
    api.today.mockReturnValue(
      of({ ...day, date: '2026-07-07', timeZone: 'Europe/Lisbon', now: '2026-07-07T22:59:59Z' }),
    );
    fixture = TestBed.createComponent(Today);
    await render();
    expect(api.today).toHaveBeenCalledTimes(1);

    // Um segundo depois da meia-noite local o dia vira e pede a leitura nova.
    vi.advanceTimersByTime(1_000);
    await render();
    expect(api.today).toHaveBeenCalledTimes(2);

    // Sem novo pedido ao segundo; o ciclo seguinte só abre 5 s depois.
    vi.advanceTimersByTime(3_000);
    await render();
    expect(api.today).toHaveBeenCalledTimes(2);
    vi.advanceTimersByTime(2_000);
    await render();
    expect(api.today).toHaveBeenCalledTimes(3);
    vi.advanceTimersByTime(4_000);
    await render();
    expect(api.today).toHaveBeenCalledTimes(3);
  });

  it('agrupa as contagens antigas sob a data explícita da última leitura', async () => {
    api.today.mockReturnValueOnce(
      of({ ...day, date: '2026-07-07', timeZone: 'Europe/Lisbon', now: '2026-07-07T22:59:59Z' }),
    );
    fixture = TestBed.createComponent(Today);
    await render();
    api.today.mockReturnValue(throwError(() => new Error('offline')));
    vi.advanceTimersByTime(1_000);
    await render();

    const html = fixture.nativeElement as HTMLElement;
    const heading = html.querySelector('#today-summary-title');
    expect(heading?.textContent).toContain('7 de julho de 2026');
    const section = html.querySelector(
      'section[aria-labelledby="today-summary-title"]',
    ) as HTMLElement;
    expect(section).not.toBeNull();
    const labels = Array.from(section.querySelectorAll('p.text-muted')).map((el) =>
      el.textContent?.trim(),
    );
    const values = Array.from(section.querySelectorAll('p.tabular-nums')).map((el) =>
      el.textContent?.trim(),
    );
    expect(labels).toEqual([
      'Marcações na data do resumo',
      'Por confirmar',
      'Concluídas',
      'Ainda por vir',
      'Cancelamentos',
      'Faltas',
    ]);
    expect(values).toEqual(['3', '1', '0', '2', '1', '0']);
    expect(section.textContent).not.toContain('Marcações hoje');
  });
});

describe('Hoje — timeout HTTP global', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      imports: [Today],
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([httpReadTimeoutInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    TestBed.inject(Session).establishmentId.set(null);
    TestBed.inject(Session).user.set(reception);
  });

  afterEach(() => {
    TestBed.inject(HttpTestingController).verify();
    vi.useRealTimers();
    TestBed.resetTestingModule();
  });

  it('recupera de um pedido pendente através do timeout HTTP global e permite repetir', async () => {
    const controller = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(Today);
    fixture.detectChanges();

    controller.expectOne('/api/today').flush(day);
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Maria Silva');

    const refresh = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('button'),
    ).find((b) => b.textContent?.includes('Atualizar'))!;
    refresh.click();
    fixture.detectChanges();

    const hung = controller.expectOne('/api/today');
    vi.advanceTimersByTime(DEFAULT_HTTP_READ_TIMEOUT_MS);
    await Promise.resolve();
    fixture.detectChanges();

    expect(hung.cancelled).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('Não foi possível atualizar');
    expect(fixture.nativeElement.textContent).toContain('demorou demasiado tempo');
    expect(refresh.getAttribute('aria-disabled')).not.toBe('true');

    refresh.click();
    fixture.detectChanges();
    controller.expectOne('/api/today').flush(day);
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).not.toContain('Não foi possível atualizar');
    fixture.destroy();
  });
});

describe('Hoje — packs a expirar e pré-ficha', () => {
  const api = { today: vi.fn() };

  const packItems = (count: number): TodayExpiringPacks['items'] =>
    Array.from({ length: Math.min(count, 5) }, (_, index) => ({
      packId: `pack-${index + 1}`,
      patientId: `pat-${index + 1}`,
      patientName: `Cliente ${index + 1}`,
      remainingSessions: index === 0 ? 1 : 3,
      expiresAt: '2026-11-20T14:30:00Z',
      emailFailed: index === 0,
    }));

  beforeEach(() => {
    vi.clearAllMocks();
    api.today.mockReturnValue(of(day));
    TestBed.configureTestingModule({
      imports: [Today],
      providers: [provideRouter([]), { provide: ClinicApi, useValue: api }],
    });
    TestBed.inject(Session).establishmentId.set(null);
  });

  async function start(user: User = reception) {
    TestBed.inject(Session).user.set(user);
    const fixture = TestBed.createComponent(Today);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  it.each([undefined, null, { count: 0, items: [] }])(
    'esconde o cartão Packs a expirar sem expiringPacks utilizável',
    async (expiringPacks) => {
      api.today.mockReturnValue(of({ ...day, expiringPacks }));
      const fixture = await start();
      expect(fixture.nativeElement.textContent).not.toContain('Packs a expirar');
    },
  );

  it('mostra até cinco packs com total, SMS falhado, ficha e excedente', async () => {
    api.today.mockReturnValue(of({ ...day, expiringPacks: { count: 7, items: packItems(7) } }));
    const fixture = await start();
    const html = fixture.nativeElement as HTMLElement;
    const text = html.textContent ?? '';

    expect(text).toContain('Packs a expirar');
    expect(text).toContain('Cliente 1');
    expect(text).toContain('Cliente 5');
    expect(text).not.toContain('Cliente 6');
    expect(text).toContain('1 sessão');
    expect(text).toContain('3 sessões');
    expect(text).toContain('20/11/2026');
    expect(text).toContain('14:30');
    expect(text).toContain('Email não enviado');
    expect(text).toContain('Mais 2 packs a expirar');

    const fichaLinks = Array.from(html.querySelectorAll('a')).filter((a) =>
      a.textContent?.includes('Ver ficha'),
    );
    expect(fichaLinks).toHaveLength(5);
    expect(fichaLinks[0].getAttribute('href')).toBe('/pacientes/pat-1');
    // gfButton garante o alvo de toque de 44 px.
    expect(fichaLinks[0].className).toContain('min-h-11');

    const allLink = Array.from(html.querySelectorAll('a')).find((a) =>
      a.textContent?.includes('Ver todos os clientes'),
    );
    expect(allLink?.getAttribute('href')).toBe('/pacientes');
    expect(allLink?.className).toContain('min-h-11');
  });

  it('permite quebrar nomes longos sem espaços nos packs e na agenda', async () => {
    const longName = 'PacienteComNomeExtremamenteLongoSemEspacosParaTesteDeQuebra';
    api.today.mockReturnValue(
      of({
        ...day,
        expiringPacks: {
          count: 1,
          items: [{ ...packItems(1)[0], patientName: longName }],
        },
        agenda: {
          ...day.agenda,
          appointments: [{ ...day.agenda.appointments[0], patientName: longName }],
        },
      }),
    );
    const fixture = await start();
    const html = fixture.nativeElement as HTMLElement;
    const names = Array.from(html.querySelectorAll('p.font-medium')).filter((p) =>
      p.textContent?.includes(longName),
    );
    expect(names).toHaveLength(2);
    names.forEach((name) => expect(name.className).toContain('wrap-anywhere'));
  });

  it('não mostra excedente quando a contagem cabe nos itens', async () => {
    api.today.mockReturnValue(of({ ...day, expiringPacks: { count: 2, items: packItems(2) } }));
    const fixture = await start();
    const text = fixture.nativeElement.textContent ?? '';
    expect(text).toContain('Packs a expirar');
    expect(text).not.toContain('Ver todos os clientes');
    expect(text).not.toContain('a expirar ·');
  });

  it('mostra etiquetas de pré-ficha mutuamente exclusivas em A seguir', async () => {
    api.today.mockReturnValue(
      of({
        ...day,
        agenda: {
          ...day.agenda,
          appointments: [
            { ...day.agenda.appointments[0], hasPreIntake: true },
            { ...day.agenda.appointments[1], preIntakePending: true },
            {
              ...day.agenda.appointments[2],
              status: 'Scheduled' as const,
              hasPreIntake: true,
              preIntakePending: true,
            },
          ],
        },
      }),
    );
    const fixture = await start();
    const next = (fixture.nativeElement as HTMLElement).querySelector(
      'section[aria-labelledby="today-next-title"]',
    ) as HTMLElement;
    const rows = Array.from(next.querySelectorAll('li'));
    const rowFor = (name: string) =>
      rows.find((row) => row.textContent?.includes(name)) as HTMLElement;

    const delivered = rowFor('Maria Silva');
    expect(delivered.textContent).toContain('Pré-ficha entregue');
    expect(delivered.textContent).not.toContain('Pré-ficha por preencher');

    const pending = rowFor('João Costa');
    expect(pending.textContent).toContain('Pré-ficha por preencher');
    expect(pending.textContent).not.toContain('Pré-ficha entregue');

    const both = rowFor('Rita Lopes');
    expect(both.textContent).toContain('Pré-ficha entregue');
    expect(both.textContent).not.toContain('Pré-ficha por preencher');
  });

  it('não mostra etiquetas de pré-ficha sem os indicadores', async () => {
    const fixture = await start();
    const text = fixture.nativeElement.textContent ?? '';
    expect(text).not.toContain('Pré-ficha entregue');
    expect(text).not.toContain('Pré-ficha por preencher');
  });

  it('limpa o cartão ao mudar de gabinete', async () => {
    api.today.mockReturnValueOnce(of({ ...day, expiringPacks: { count: 3, items: packItems(3) } }));
    const fixture = await start();
    expect(fixture.nativeElement.textContent).toContain('Packs a expirar');

    api.today.mockReturnValue(of(day));
    const session = TestBed.inject(Session);
    session.establishmentId.set('other');
    session.user.set({ ...reception, clinicId: 'other' });
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).not.toContain('Packs a expirar');
    expect(fixture.nativeElement.textContent).toContain('Maria Silva');
  });

  it('remove o cartão quando o acesso é recusado', async () => {
    api.today.mockReturnValueOnce(of({ ...day, expiringPacks: { count: 3, items: packItems(3) } }));
    const fixture = await start();
    expect(fixture.nativeElement.textContent).toContain('Packs a expirar');

    api.today.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 403 })));
    const button = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('button'),
    ).find((item) => item.textContent?.includes('Atualizar'));
    button?.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).not.toContain('Packs a expirar');
    expect(fixture.nativeElement.textContent).not.toContain('Maria Silva');
  });
});
