import { HttpErrorResponse } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { Appointment, TodayExpiringPacks, TodayView, User } from '../../core/models';
import { Today } from './today';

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

function appointment(
  id: string,
  patient: string,
  status: Appointment['status'],
  startsAt: string,
  endsAt: string,
): Appointment {
  return {
    id,
    patientId: 'patient',
    patientName: patient,
    serviceId: 'service',
    serviceName: 'Consulta',
    practitionerId: 'ana',
    practitionerName: 'Ana',
    startsAt,
    endsAt,
    status,
    version: 1,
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
  const api = { today: vi.fn() };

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

  it('resume o dia e leva cada aviso ao ecrã que o resolve', async () => {
    const fixture = await start(reception);
    const html = fixture.nativeElement as HTMLElement;
    const text = html.textContent ?? '';

    expect(api.today).toHaveBeenCalledTimes(1);
    expect(html.querySelector('h1')?.textContent).toBe('Hoje');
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

  it('não mostra ao funcionário avisos de caixa, contactos ou mensagens', async () => {
    const fixture = await start(practitioner);
    const text = fixture.nativeElement.textContent ?? '';

    expect(text).toContain('Consultas por confirmar');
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

  it('exclui consultas concluídas de A seguir mesmo que a hora de fim ainda seja futura', async () => {
    api.today.mockReturnValue(
      of({
        ...day,
        agenda: {
          ...day.agenda,
          appointments: [
            appointment(
              'done',
              'Paciente concluído',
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
    expect(fixture.nativeElement.textContent).not.toContain('Paciente concluído');
    expect(fixture.nativeElement.textContent).toContain('Maria Silva');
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
});

describe('Hoje — atualização controlada', () => {
  const api = { today: vi.fn() };
  let fixture: ComponentFixture<Today>;
  let visibility: 'visible' | 'hidden';

  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval', 'Date', 'performance'] });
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

  it('atualiza a cada 60 segundos e manualmente sem esconder o resumo', async () => {
    fixture = TestBed.createComponent(Today);
    await render();
    vi.advanceTimersByTime(59_000);
    expect(api.today).toHaveBeenCalledTimes(1);
    vi.advanceTimersByTime(1_000);
    await render();
    expect(api.today).toHaveBeenCalledTimes(2);
    const pending = new Subject<TodayView>();
    api.today.mockReturnValue(pending);
    expect(button('Atualizar')).toBeDefined();
    button('Atualizar')!.click();
    await render();
    expect(fixture.nativeElement.textContent).toContain('Maria Silva');
    expect(fixture.nativeElement.querySelector('gf-skeleton')).toBeNull();
    vi.advanceTimersByTime(120_000);
    expect(api.today).toHaveBeenCalledTimes(3);
    expect(pending.observed).toBe(true);
    fixture.destroy();
    expect(pending.observed).toBe(false);
    vi.advanceTimersByTime(120_000);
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
    vi.advanceTimersByTime(60_000);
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
    expect(text).toContain('07/11/2026');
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
    expect(fixture.nativeElement.textContent).toContain('08/11/2026');
  });

  it('avança A decorrer e retira consultas terminadas sem recalcular contagens', async () => {
    api.today.mockReturnValue(of({ ...day, now: '2026-11-07T10:59:59Z' }));
    fixture = TestBed.createComponent(Today);
    await render();
    expect(fixture.nativeElement.textContent).not.toContain('A decorrer');
    api.today.mockReturnValue(throwError(() => new Error('offline')));
    vi.advanceTimersByTime(1_000);
    await render();
    expect(fixture.nativeElement.textContent).toContain('A decorrer');
    vi.advanceTimersByTime(30 * 60_000);
    await render();
    expect(fixture.nativeElement.textContent).not.toContain('Maria Silva');
    expect(fixture.componentInstance['data']()?.agenda.remaining).toBe(2);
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
              'Paciente sintético',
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
    expect(fixture.nativeElement.textContent).toContain('A decorrer');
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
});

describe('Hoje — packs a expirar e pré-ficha', () => {
  const api = { today: vi.fn() };

  const packItems = (count: number): TodayExpiringPacks['items'] =>
    Array.from({ length: Math.min(count, 5) }, (_, index) => ({
      packId: `pack-${index + 1}`,
      patientId: `pat-${index + 1}`,
      patientName: `Paciente ${index + 1}`,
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
    expect(text).toContain('Paciente 1');
    expect(text).toContain('Paciente 5');
    expect(text).not.toContain('Paciente 6');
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

    const allLink = Array.from(html.querySelectorAll('a')).find((a) =>
      a.textContent?.includes('Ver todos os pacientes'),
    );
    expect(allLink?.getAttribute('href')).toBe('/pacientes');
  });

  it('não mostra excedente quando a contagem cabe nos itens', async () => {
    api.today.mockReturnValue(of({ ...day, expiringPacks: { count: 2, items: packItems(2) } }));
    const fixture = await start();
    const text = fixture.nativeElement.textContent ?? '';
    expect(text).toContain('Packs a expirar');
    expect(text).not.toContain('Ver todos os pacientes');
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
