import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { EquipmentBoard, EquipmentBoardItem, User } from '../../core/models';
import { EquipmentBoardPage } from './equipment-board';

const reception: User = {
  id: 'reception',
  name: 'Sofia Marques',
  roles: ['Reception'],
  clinicId: 'clinic',
  clinicName: 'Solários Centro',
  timeZone: 'Europe/Lisbon',
  activeModules: ['Core'],
  capabilities: ['Agenda.ReadTeam', 'Appointments.Manage', 'Patients.Manage', 'Slots.Search'],
};

function machine(id: string, overrides: Partial<EquipmentBoardItem> = {}): EquipmentBoardItem {
  return {
    id,
    name: `Solário ${id}`,
    imageUrl: null,
    active: true,
    inMaintenance: false,
    cleanupMinutes: 5,
    status: 'Free',
    currentEndsAtUtc: null,
    busyUntilUtc: null,
    nextFreeStartsAtUtc: '2026-11-07T10:25:00Z',
    nextFreeServiceId: 'svc-20',
    nextFreeServiceName: 'Solário 20 min',
    nextFreeDurationMinutes: 20,
    nextFreePractitionerId: 'ana',
    sessions: [],
    ...overrides,
  };
}

// Winter: Lisbon is UTC+0, so 10:22Z reads as 10:22.
const board: EquipmentBoard = {
  date: '2026-11-07',
  timeZone: 'Europe/Lisbon',
  nowUtc: '2026-11-07T10:22:00Z',
  items: [
    machine('A', {
      status: 'Cleaning',
      busyUntilUtc: '2026-11-07T10:25:00Z',
      sessions: [
        {
          appointmentId: 'ap1',
          startsAtUtc: '2026-11-07T10:00:00Z',
          endsAtUtc: '2026-11-07T10:20:00Z',
          busyUntilUtc: '2026-11-07T10:25:00Z',
          patientName: 'Ana Silva',
          serviceName: 'Solário 20 min',
          durationMinutes: 20,
          status: 'Scheduled',
        },
      ],
    }),
    machine('B', {
      status: 'InSession',
      currentEndsAtUtc: '2026-11-07T10:30:00Z',
      busyUntilUtc: '2026-11-07T10:30:00Z',
      nextFreeStartsAtUtc: '2026-11-07T10:30:00Z',
    }),
    machine('C', {
      status: 'Maintenance',
      inMaintenance: true,
      nextFreeStartsAtUtc: null,
      nextFreeServiceId: null,
    }),
  ],
};

describe('Máquinas hoje', () => {
  const api = {
    equipmentBoard: vi.fn(),
    services: vi.fn(),
    practitioners: vi.fn(),
    patients: vi.fn(),
  };

  const showModal = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'showModal');

  afterEach(() => {
    if (showModal) Object.defineProperty(HTMLDialogElement.prototype, 'showModal', showModal);
    else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
  });

  beforeEach(() => {
    vi.clearAllMocks();
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
      configurable: true,
      value: vi.fn(),
    });
    api.equipmentBoard.mockReturnValue(of(board));
    api.services.mockReturnValue(
      of([
        { id: 'svc-other', name: 'Marcação', durationMinutes: 45, price: 30, active: true },
        { id: 'svc-20', name: 'Solário 20 min', durationMinutes: 20, price: 12, active: true },
      ]),
    );
    api.practitioners.mockReturnValue(
      of([
        { id: 'ana', name: 'Ana', active: true },
        { id: 'rui', name: 'Rui', active: true },
      ]),
    );
    api.patients.mockReturnValue(of([]));
    TestBed.configureTestingModule({
      imports: [EquipmentBoardPage],
      providers: [provideRouter([]), { provide: ClinicApi, useValue: api }],
    });
    TestBed.inject(Session).establishmentId.set(null);
    TestBed.inject(Session).user.set(reception);
  });

  async function start() {
    const fixture = TestBed.createComponent(EquipmentBoardPage);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  function card(html: HTMLElement, id: string): HTMLElement {
    return html.querySelector(`[data-machine="${id}"]`) as HTMLElement;
  }

  it('mostra o estado de cada máquina calculado pelo servidor e a próxima vaga', async () => {
    const fixture = await start();
    const html = fixture.nativeElement as HTMLElement;

    expect(api.equipmentBoard).toHaveBeenCalledTimes(1);
    expect(html.querySelector('h1')?.textContent?.trim()).toBe('Máquinas hoje');
    const cleaning = card(html, 'A');
    expect(cleaning.querySelector('[data-testid="status"]')?.textContent?.trim()).toBe(
      'Em limpeza',
    );
    expect(cleaning.classList).toContain('bg-warning-soft');
    expect(cleaning.querySelector('[data-testid="next-free"]')?.textContent?.trim()).toBe('10:25');
    expect(cleaning.querySelector('[data-testid="countdown"]')?.textContent).toContain(
      'livre dentro de 3 min',
    );
    const running = card(html, 'B');
    expect(running.querySelector('[data-testid="status"]')?.textContent?.trim()).toBe('Em sessão');
    expect(running.querySelector('[data-testid="countdown"]')?.textContent).toContain(
      'Termina dentro de 8 min',
    );
    const broken = card(html, 'C');
    expect(broken.querySelector('[data-testid="status"]')?.textContent?.trim()).toBe(
      'Em manutenção',
    );
    expect(broken.querySelector('[data-testid="next-free"]')?.textContent).toContain(
      'Sem marcações até terminar a manutenção',
    );
  });

  it('ao escolher uma máquina lista as sessões do dia com a limpeza e permite marcar', async () => {
    const fixture = await start();
    const html = fixture.nativeElement as HTMLElement;
    card(html, 'A').click();
    fixture.detectChanges();

    expect(card(html, 'A').getAttribute('aria-pressed')).toBe('true');
    expect(html.querySelector('[data-testid="next-free-service"]')?.textContent?.trim()).toBe(
      'Próxima vaga para Solário 20 min.',
    );
    const sessions = html.querySelector('[data-testid="machine-sessions"]')?.textContent ?? '';
    expect(sessions).toContain('10:00–10:20 · Ana Silva · Solário 20 min · +5 min limpeza');
    const book = Array.from(html.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Marcar agora'),
    );
    expect(book?.textContent).toContain('10:25');

    book!.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const editor = html.querySelector('gf-booking-editor') as HTMLElement;
    expect(editor).not.toBeNull();
    const selects = Array.from(editor.querySelectorAll('select')).map((x) => x.value);
    expect(selects).toEqual(expect.arrayContaining(['svc-20', 'ana']));
    const startsAt = editor.querySelector<HTMLInputElement>('input[type="datetime-local"]');
    expect(startsAt?.value).toBe('2026-11-07T10:25');
  });

  it('uma sessão sem identificação mostra «Ocupada» em vez do serviço', async () => {
    api.equipmentBoard.mockReturnValue(
      of({
        ...board,
        items: [
          machine('D', {
            sessions: [
              {
                appointmentId: null,
                startsAtUtc: '2026-11-07T09:00:00Z',
                endsAtUtc: '2026-11-07T09:20:00Z',
                busyUntilUtc: '2026-11-07T09:25:00Z',
                patientName: null,
                serviceName: null,
                durationMinutes: 20,
                status: 'Scheduled',
              },
            ],
          }),
        ],
      }),
    );
    const fixture = await start();
    const html = fixture.nativeElement as HTMLElement;
    card(html, 'D').click();
    fixture.detectChanges();

    const sessions = html.querySelector('[data-testid="machine-sessions"]')?.textContent ?? '';
    expect(sessions).toContain('09:00–09:20 · Ocupada · +5 min limpeza');
    expect(sessions).not.toContain('Cliente de outro profissional');
  });

  it('acrescenta a duração entre parênteses quando o nome do serviço ainda não a inclui', async () => {
    api.equipmentBoard.mockReturnValue(
      of({
        ...board,
        items: [
          machine('A', {
            nextFreeServiceName: 'Solário vertical',
            nextFreeDurationMinutes: 15,
          }),
        ],
      }),
    );
    const fixture = await start();
    const html = fixture.nativeElement as HTMLElement;
    card(html, 'A').click();
    fixture.detectChanges();

    expect(html.querySelector('[data-testid="next-free-service"]')?.textContent?.trim()).toBe(
      'Próxima vaga para Solário vertical (15 min).',
    );
  });

  it('uma falha de atualização conserva a última leitura e avisa', async () => {
    const fixture = await start();
    const html = fixture.nativeElement as HTMLElement;
    api.equipmentBoard.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 503, statusText: 'Unavailable' })),
    );
    const refresh = Array.from(html.querySelectorAll('button')).find(
      (b) => b.textContent?.trim() === 'Atualizar',
    )!;
    refresh.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.equipmentBoard).toHaveBeenCalledTimes(2);
    expect(html.querySelector('[data-testid="stale-board"]')?.textContent).toContain(
      'Mostra a leitura das 10:22',
    );
    expect(card(html, 'A')).not.toBeNull();
    expect(card(html, 'B').querySelector('[data-testid="status"]')?.textContent?.trim()).toBe(
      'Em sessão',
    );
  });

  it('sem acesso remove a leitura anterior', async () => {
    const fixture = await start();
    const html = fixture.nativeElement as HTMLElement;
    api.equipmentBoard.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 403, statusText: 'Forbidden' })),
    );
    Array.from(html.querySelectorAll('button'))
      .find((b) => b.textContent?.trim() === 'Atualizar')!
      .click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(card(html, 'A')).toBeNull();
    expect(html.querySelector('gf-alert')).not.toBeNull();
  });

  describe('relógio de atualização', () => {
    let visibility: DocumentVisibilityState;
    let fixture: Awaited<ReturnType<typeof start>> | undefined;

    beforeEach(() => {
      visibility = 'visible';
      vi.spyOn(document, 'visibilityState', 'get').mockImplementation(() => visibility);
      vi.useFakeTimers({
        toFake: [
          'setTimeout',
          'clearTimeout',
          'setInterval',
          'clearInterval',
          'Date',
          'performance',
        ],
      });
    });

    afterEach(() => {
      fixture?.destroy();
      fixture = undefined;
      // Spies created after useFakeTimers captured the fake implementations; restore them before
      // switching back, otherwise the global cleanup would reinstall fake timers in real tests.
      vi.restoreAllMocks();
      vi.useRealTimers();
    });

    async function render() {
      fixture = TestBed.createComponent(EquipmentBoardPage);
      fixture.detectChanges();
      await Promise.resolve();
      fixture.detectChanges();
      return fixture;
    }

    it('não verifica a cada segundo: só acorda no limite do minuto ou no refresh', async () => {
      const intervalSpy = vi.spyOn(globalThis, 'setInterval');
      const timeoutSpy = vi.spyOn(globalThis, 'setTimeout');
      await render();

      // jsdom polyfills requestAnimationFrame with a ~16 ms interval; the board must not add its own 1 Hz one.
      expect(intervalSpy.mock.calls.filter((call) => call[1] === 1000)).toEqual([]);
      const armed = vi.getTimerCount();
      expect(armed).toBeGreaterThanOrEqual(1);

      // Idle for 10 s: no tick fires (the old 1 Hz interval would have run ~10 times).
      vi.advanceTimersByTime(10_000);
      fixture!.detectChanges();
      expect(api.equipmentBoard).toHaveBeenCalledTimes(1);
      expect(vi.getTimerCount()).toBe(armed);

      // Over 65 s there are only a handful of re-arms, never one per second.
      vi.advanceTimersByTime(55_000);
      await Promise.resolve();
      fixture!.detectChanges();
      expect(api.equipmentBoard).toHaveBeenCalledTimes(2);
      expect(timeoutSpy.mock.calls.length).toBeLessThanOrEqual(10);
      expect(vi.getTimerCount()).toBe(armed);
    });

    it('limpa o temporizador ao ficar oculto e retoma ao ficar visível', async () => {
      await render();
      const armed = vi.getTimerCount();
      expect(armed).toBeGreaterThanOrEqual(1);

      visibility = 'hidden';
      document.dispatchEvent(new Event('visibilitychange'));
      expect(vi.getTimerCount()).toBe(armed - 1);

      vi.advanceTimersByTime(30_000);
      await Promise.resolve();
      fixture!.detectChanges();
      expect(api.equipmentBoard).toHaveBeenCalledTimes(1);
      expect(vi.getTimerCount()).toBe(armed - 1);

      visibility = 'visible';
      document.dispatchEvent(new Event('visibilitychange'));
      fixture!.detectChanges();
      expect(vi.getTimerCount()).toBe(armed);

      vi.advanceTimersByTime(30_000);
      await Promise.resolve();
      fixture!.detectChanges();
      expect(api.equipmentBoard).toHaveBeenCalledTimes(2);
      expect(vi.getTimerCount()).toBe(armed);
    });

    it('desarma o temporizador ao perder o acesso e rearma ao recuperar', async () => {
      await render();
      expect(api.equipmentBoard).toHaveBeenCalledTimes(1);

      api.equipmentBoard.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 403, statusText: 'Forbidden' })),
      );
      const retryButton = () =>
        Array.from((fixture!.nativeElement as HTMLElement).querySelectorAll('button')).find(
          (b) =>
            b.textContent?.trim() === 'Tentar novamente' || b.textContent?.trim() === 'Atualizar',
        )!;
      retryButton().click();
      fixture!.detectChanges();
      await Promise.resolve();
      fixture!.detectChanges();
      expect(api.equipmentBoard).toHaveBeenCalledTimes(2);

      // 65 s sem acesso: nenhum callback do temporizador nem pedido extra.
      const deniedTimers = vi.getTimerCount();
      vi.advanceTimersByTime(65_000);
      await Promise.resolve();
      fixture!.detectChanges();
      expect(api.equipmentBoard).toHaveBeenCalledTimes(2);
      expect(vi.getTimerCount()).toBe(deniedTimers);

      // Recuperação: o polling volta a armar e volta a pedir dentro do refresh de 60 s.
      api.equipmentBoard.mockReturnValue(of(board));
      retryButton().click();
      fixture!.detectChanges();
      await Promise.resolve();
      fixture!.detectChanges();
      expect(api.equipmentBoard).toHaveBeenCalledTimes(3);
      expect(vi.getTimerCount()).toBeGreaterThan(deniedTimers);

      vi.advanceTimersByTime(65_000);
      await Promise.resolve();
      fixture!.detectChanges();
      expect(api.equipmentBoard).toHaveBeenCalledTimes(4);
    });
  });
});
