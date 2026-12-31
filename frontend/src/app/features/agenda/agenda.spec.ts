import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { ActivatedRoute, convertToParamMap, provideRouter, Router } from '@angular/router';
import { firstValueFrom, of, Subject, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { Appointment } from '../../core/models';
import { ToastService } from '../../shared/ui/toast';
import { OnlineBookingApi } from '../online-booking/online-booking-api';
import { Agenda } from './agenda';
import { BookingEditor } from './booking-editor';

describe('Agenda partilhada por funcionário', () => {
  const query = new Subject<ReturnType<typeof convertToParamMap>>();
  let currentQuery = convertToParamMap({});
  const linkTo = (params: Record<string, string>) => {
    currentQuery = convertToParamMap(params);
    query.next(currentQuery);
  };
  const route = {
    queryParamMap: query,
    get snapshot() {
      return { queryParamMap: currentQuery };
    },
  };
  const first: Appointment = {
    id: 'a',
    patientId: 'pa',
    patientName: 'João Santos',
    patientPhone: '+351 912 345 678',
    serviceId: 'service',
    serviceName: 'Marcação',
    practitionerId: 'ana',
    practitionerName: 'Ana',
    startsAt: '2030-01-07T10:00:00Z',
    endsAt: '2030-01-07T10:45:00Z',
    status: 'Scheduled',
    version: 1,
  };
  const second: Appointment = {
    ...first,
    id: 'b',
    patientId: 'pb',
    patientName: 'Maria',
    patientPhone: '919000001',
    practitionerId: 'bruno',
    practitionerName: 'Bruno',
  };
  const resources = [
    { id: 'ana', name: 'Ana', active: true },
    { id: 'bruno', name: 'Bruno', active: true },
  ];
  const api = {
    teamAgenda: vi.fn(),
    appointments: vi.fn(),
    appointment: vi.fn(),
    services: vi.fn(),
    practitioners: vi.fn(),
    bookingPatients: vi.fn(),
    patients: vi.fn(),
  };
  const pending = vi.fn();
  beforeEach(() => {
    vi.clearAllMocks();
    currentQuery = convertToParamMap({});
    api.teamAgenda.mockReturnValue(of({ resources, appointments: [first, second] }));
    api.services.mockReturnValue(of([]));
    api.practitioners.mockReturnValue(of(resources));
    api.bookingPatients.mockReturnValue(of([]));
    api.patients.mockReturnValue(of([]));
    TestBed.configureTestingModule({
      imports: [Agenda],
      providers: [
        provideRouter([]),
        { provide: ClinicApi, useValue: api },
        { provide: OnlineBookingApi, useValue: { pending } },
        { provide: ActivatedRoute, useValue: route },
      ],
    });
    TestBed.inject(Session).user.set({
      id: 'employee',
      name: 'Ana',
      roles: ['Practitioner'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'UTC',
      practitionerId: 'ana',
      capabilities: ['Agenda.ReadOwn', 'Agenda.ReadBoard', 'Appointments.Manage'],
    });
  });
  afterEach(() => {
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
    localStorage.clear();
  });
  it('abre um dia futuro às 08:00 em vez da primeira marcação', async () => {
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    expect(html.querySelector<HTMLElement>('.resource-scroll')?.scrollTop).toBe(32 * 28);
  });

  it('abre o seletor nativo ao ativar a data da barra e aplica o dia escolhido', async () => {
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    const input = html.querySelector<HTMLInputElement>('input[type=date]')!;
    const showPicker = vi.fn();
    Object.defineProperty(input, 'showPicker', { value: showPicker });
    const trigger = html.querySelector<HTMLButtonElement>('button[aria-label^="Escolher data"]');
    expect(trigger).not.toBeNull();
    trigger!.click();
    expect(showPicker).toHaveBeenCalledOnce();
    input.value = '2030-01-09';
    input.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(trigger?.textContent).toContain('09/01');
    expect(api.teamAgenda).toHaveBeenLastCalledWith('2030-01-09T00:00:00Z', '2030-01-10T00:00:00Z');
  });

  it('inclui cliente, horário, serviço, profissional e estado no título do cartão semanal', async () => {
    const fixture = await mount();
    fixture.componentInstance['mode'].set('week');
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    const card = html.querySelector<HTMLElement>('.calendar.week .appointment')!;
    expect(card.title).toContain(first.patientName);
    expect(card.title).toContain('10:00–10:45');
    expect(card.title).toContain(first.serviceName);
    expect(card.title).toContain(first.practitionerName);
    expect(card.title).toContain('Agendada');
  });

  it('abre a semana de 24 horas na hora atual quando inclui hoje', async () => {
    vi.spyOn(HTMLElement.prototype, 'offsetTop', 'get').mockImplementation(function (
      this: HTMLElement,
    ) {
      return this.dataset['weekHour'] ? 48 + Number(this.dataset['weekHour']) * 56 : 0;
    });
    vi.spyOn(HTMLElement.prototype, 'offsetHeight', 'get').mockImplementation(function (
      this: HTMLElement,
    ) {
      return this.classList.contains('week-heading') ? 48 : 0;
    });
    const fixture = await mount();
    fixture.componentInstance['now'].set(Date.parse('2030-01-07T11:30:00Z'));
    fixture.componentInstance['weekAllHours'].set(true);
    fixture.componentInstance['mode'].set('week');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    expect(html.querySelector<HTMLElement>('.calendar-scroll')?.scrollTop).toBe(11 * 56);
  });

  it('abre a lista por confirmar no dia indicado e exclui marcações confirmadas', async () => {
    api.teamAgenda.mockReturnValue(
      of({ resources, appointments: [first, { ...second, status: 'Confirmed' }] }),
    );
    const fixture = await mount();
    linkTo({ date: '2030-01-08', view: 'list', status: 'unconfirmed' });
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    expect(html.querySelector<HTMLInputElement>('input[type=date]')?.value).toBe('2030-01-08');
    expect(html.querySelector('.resource-scroll')).toBeNull();
    const body = html.querySelector('tbody')!;
    expect(body.textContent).toContain(first.patientName);
    expect(body.textContent).not.toContain(second.patientName);
  });

  it('começa na lista no telemóvel e permite mudar a única coluna da grelha', async () => {
    vi.stubGlobal(
      'matchMedia',
      () => Object.assign(new EventTarget(), { matches: true }) as MediaQueryList,
    );
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    const more = html.querySelector<HTMLButtonElement>('[aria-controls="agenda-more"]')!;
    const panel = html.querySelector<HTMLElement>('#agenda-more')!;
    expect(more.getAttribute('aria-expanded')).toBe('false');
    expect(panel.hidden).toBe(true);
    more.click();
    fixture.detectChanges();
    expect(more.getAttribute('aria-expanded')).toBe('true');
    expect(panel.hidden).toBe(false);
    expect(panel.querySelector('select')?.value).toBe('');
    const toggle = html.querySelector('[aria-label="Formato da agenda"]')!;
    expect(toggle.querySelector('[aria-pressed=true]')?.textContent?.trim()).toBe('Lista');
    expect(html.querySelectorAll('.resource-heading')).toHaveLength(0);
    toggle.querySelector<HTMLButtonElement>('button')!.click();
    fixture.detectChanges();
    expect(panel.hidden).toBe(true);
    expect(document.activeElement).toBe(more);
    expect(html.querySelectorAll('.resource-heading')).toHaveLength(1);
    expect(html.querySelector('.resource-heading')?.textContent).toContain('Ana');
    more.click();
    fixture.detectChanges();
    expect(panel.querySelector('select')).toBeNull();
    const chips = panel.querySelector('[aria-label="Profissional na grelha"]')!;
    chips.querySelectorAll('button')[1].click();
    fixture.detectChanges();
    expect(html.querySelectorAll('.resource-heading')).toHaveLength(1);
    expect(html.querySelector('.resource-heading')?.textContent).toContain('Bruno');
  });

  it('mostra em Mais os pedidos online da leitura existente, com nome acessível', async () => {
    vi.stubGlobal(
      'matchMedia',
      () => Object.assign(new EventTarget(), { matches: true }) as MediaQueryList,
    );
    pending.mockReturnValueOnce(of([])).mockReturnValueOnce(of([{ id: 'r1' }, { id: 'r2' }]));
    TestBed.inject(Session).user.update((user) => ({
      ...user!,
      roles: ['Reception'],
      activeModules: ['OnlineBooking'],
    }));
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    const more = html.querySelector<HTMLButtonElement>('[aria-controls="agenda-more"]')!;
    expect(more.querySelector('gf-badge')).toBeNull();
    expect(more.textContent?.trim()).toBe('Mais');
    expect(pending).toHaveBeenCalledOnce();

    fixture.componentInstance['pollTick'].update((tick) => tick + 1);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(more.getAttribute('aria-expanded')).toBe('false');
    expect(more.querySelector('gf-badge')?.textContent?.trim()).toBe('2');
    expect(more.getAttribute('aria-label')).toBe('Mais opções, 2 pedidos online por responder');
    expect(pending).toHaveBeenCalledTimes(2);
  });

  it('abre a pesquisa móvel com foco no campo e devolve o foco ao fechar', async () => {
    vi.stubGlobal(
      'matchMedia',
      () => Object.assign(new EventTarget(), { matches: true }) as MediaQueryList,
    );
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    const trigger = html.querySelector<HTMLButtonElement>('[aria-controls="agenda-search"]')!;
    const panel = html.querySelector<HTMLElement>('#agenda-search')!;
    const field = panel.querySelector<HTMLInputElement>('input')!;
    expect(panel.hidden).toBe(true);
    expect(trigger.getAttribute('aria-expanded')).toBe('false');
    trigger.click();
    fixture.detectChanges();
    expect(panel.hidden).toBe(false);
    expect(trigger.getAttribute('aria-expanded')).toBe('true');
    expect(document.activeElement).toBe(field);

    field.value = 'Maria';
    field.dispatchEvent(new Event('input'));
    field.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    fixture.detectChanges();
    expect(panel.hidden).toBe(true);
    expect(trigger.getAttribute('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(trigger);

    trigger.click();
    fixture.detectChanges();
    expect(field.value).toBe('Maria');
    expect(document.activeElement).toBe(field);
  });

  it('abre o resumo autorizado ao ativar uma linha da lista móvel', async () => {
    vi.stubGlobal(
      'matchMedia',
      () => Object.assign(new EventTarget(), { matches: true }) as MediaQueryList,
    );
    api.teamAgenda.mockReturnValue(
      of({ resources, appointments: [{ ...second, attendance: 'Arrived' }] }),
    );
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    const row = html.querySelector<HTMLButtonElement>(
      '[aria-label="Lista de marcações"] li button',
    );
    expect(row?.textContent).toContain('Na receção · Chegou');
    expect(row?.textContent).toContain(second.serviceName);
    row!.click();
    fixture.detectChanges();
    expect(html.querySelector('gf-dialog')?.textContent).toContain(second.patientName);
    expect(api.appointment).not.toHaveBeenCalled();
  });
  async function mount() {
    const fixture = TestBed.createComponent(Agenda);
    fixture.detectChanges();
    const date = fixture.nativeElement.querySelector('input[type=date]') as HTMLInputElement;
    date.value = '2030-01-07';
    date.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  it('pede confirmação ao sair da agenda com uma nova marcação por guardar', async () => {
    api.services.mockReturnValue(
      of([{ id: 'service', name: 'Avaliação', active: true, durationMinutes: 45, price: 40 }]),
    );
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    const button = (label: string) =>
      Array.from(html.querySelectorAll<HTMLButtonElement>('button')).find(
        (candidate) => candidate.textContent?.trim() === label,
      )!;
    button('Nova marcação').click();
    await fixture.whenStable();
    fixture.detectChanges();
    const editor = html.querySelector('gf-booking-editor')!;
    const search = editor.querySelector<HTMLInputElement>('input[type="search"]')!;
    search.value = 'Cliente de demonstração';
    search.dispatchEvent(new Event('input'));
    expect(fixture.componentInstance.hasUnsavedChanges()).toBe(true);

    const keep = firstValueFrom(fixture.componentInstance.requestLeaveConfirmation());
    fixture.detectChanges();
    expect(editor.querySelector('h2')?.textContent).toContain('Descartar a marcação?');
    button('Continuar a editar').click();
    expect(await keep).toBe(false);
    fixture.detectChanges();
    expect(search.value).toBe('Cliente de demonstração');

    const discard = firstValueFrom(fixture.componentInstance.requestLeaveConfirmation());
    fixture.detectChanges();
    button('Descartar marcação').click();
    expect(await discard).toBe(true);
  });

  it('Nova marcação na grelha estreita preenche o profissional visível', async () => {
    vi.stubGlobal(
      'matchMedia',
      () => Object.assign(new EventTarget(), { matches: true }) as MediaQueryList,
    );
    api.services.mockReturnValue(
      of([{ id: 'service', name: 'Avaliação', active: true, durationMinutes: 45, price: 40 }]),
    );
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    chooseLayout(html, 'Grelha');
    fixture.detectChanges();
    const visibleSlot = html.querySelector<HTMLButtonElement>('.slot-button')!;
    const id = visibleSlot.dataset['slot']!.split(':')[0];
    Array.from(html.querySelectorAll<HTMLButtonElement>('button'))
      .find((button) => button.textContent?.trim() === 'Nova marcação')!
      .click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(
      html.querySelector<HTMLSelectElement>('gf-booking-editor [formcontrolname="practitionerId"]')
        ?.value,
    ).toBe(id);
  });

  it('oculta o + das vagas em dispositivos sem hover até ao foco ou toque', async () => {
    const fixture = await mount();
    const slot = (fixture.nativeElement as HTMLElement).querySelector('.slot-button')!;
    expect(slot?.textContent?.trim()).toBe('+');
    const rules = Array.from(document.styleSheets).flatMap((sheet) => Array.from(sheet.cssRules));
    const touchRules = rules
      .filter((rule): rule is CSSMediaRule => rule instanceof CSSMediaRule)
      .filter((rule) => rule.conditionText.replace(/\s/g, '') === '(hover:none)')
      .flatMap((rule) => Array.from(rule.cssRules));
    expect(
      touchRules
        .filter((rule): rule is CSSStyleRule => rule instanceof CSSStyleRule)
        .find((rule) => slot.matches(rule.selectorText.replace(/^gf-agenda /, '')))
        ?.style.getPropertyValue('color'),
    ).toBe('transparent');
  });
  function chooseLayout(html: HTMLElement, label: 'Grelha' | 'Lista') {
    Array.from(html.querySelectorAll<HTMLButtonElement>('[aria-label="Formato da agenda"] button'))
      .find((button) => button.textContent?.trim() === label)!
      .click();
  }
  it('abre todas as canceladas agrupadas e permite consultar uma marcação sem alterar permissões', async () => {
    const cancelled = ['c1', 'c2', 'c3', 'c4'].map((id) => ({
      ...second,
      practitionerId: 'bruno',
      id,
      patientName: 'Cliente fictício ' + id,
      status: 'Cancelled' as const,
    }));
    api.teamAgenda.mockReturnValue(of({ resources, appointments: cancelled }));
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    const group = html.querySelector<HTMLButtonElement>('[data-cancelled-group]')!;
    expect(html.querySelectorAll('.resource-appointment')).toHaveLength(1);
    expect(group.textContent).toContain('4 canceladas');
    group.click();
    fixture.detectChanges();
    const items = html.querySelectorAll<HTMLButtonElement>('gf-dialog button[gfButton]');
    expect(items).toHaveLength(4);
    items[3].click();
    fixture.detectChanges();
    expect(fixture.componentInstance['cancelledGroup']()).toEqual([]);
    expect(fixture.componentInstance['preview']()?.id).toBe('c4');
    expect(fixture.componentInstance['detail']()).toBeNull();
    group.click();
    fixture.detectChanges();
    expect(fixture.componentInstance['cancelledGroup']()).toHaveLength(4);
    fixture.componentInstance['date'].set('2030-01-08');
    fixture.detectChanges();
    expect(fixture.componentInstance['cancelledGroup']()).toEqual([]);
  });
  it('mostra o título visível e uma só ação principal no cabeçalho', async () => {
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    const header = html.querySelector('.agenda-toolbar')!;
    expect(header.querySelector('h1')?.classList).not.toContain('sr-only');
    expect(header.querySelector('button.bg-brand-700')?.textContent).toContain('Nova marcação');
    const primaries = Array.from(html.querySelectorAll('button[gfButton]')).filter((button) =>
      button.classList.contains('bg-brand-700'),
    );
    expect(primaries).toHaveLength(1);
    const pressed = html.querySelector('[aria-label="Vista da agenda"] [aria-pressed="true"]');
    expect(pressed?.textContent?.trim()).toBe('Dia');
  });

  it('não oferece nova marcação no cabeçalho sem permissão para marcar', async () => {
    TestBed.inject(Session).user.update((user) => ({
      ...user!,
      capabilities: ['Agenda.ReadOwn', 'Agenda.ReadBoard'],
    }));
    const fixture = await mount();
    expect(fixture.nativeElement.querySelector('.agenda-toolbar button.bg-brand-700')).toBeNull();
  });

  it('mostra esqueletos e um estado acessível enquanto a agenda carrega', () => {
    api.teamAgenda.mockReturnValue(new Subject());
    const fixture = TestBed.createComponent(Agenda);
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    const status = html.querySelector('p[role="status"]') as HTMLElement;
    expect(status.textContent).toContain('A carregar a agenda');
    expect(status.classList).toContain('sr-only');
    expect(html.querySelector('[data-agenda-skeleton]')).not.toBeNull();
  });

  it('mantém os dados do mesmo período e avisa quando a atualização falha', async () => {
    const fixture = await mount();
    api.teamAgenda.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    fixture.componentInstance['reload']();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    expect(html.querySelectorAll('.resource-appointment')).toHaveLength(2);
    expect(html.textContent).toContain('Não foi possível atualizar a agenda');
    expect(html.querySelector('.resource-heading')?.textContent).toContain('1 marcação');

    api.teamAgenda.mockReturnValue(of({ resources, appointments: [first] }));
    fixture.componentInstance['reload']();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(html.querySelectorAll('.resource-appointment')).toHaveLength(1);
    expect(html.textContent).not.toContain('Não foi possível atualizar a agenda');
  });

  it('mostra feedback e bloqueia novas tentativas enquanto atualiza o quadro obsoleto', async () => {
    const fixture = await mount();
    api.teamAgenda.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })));
    fixture.componentInstance['reload']();
    fixture.detectChanges();
    const pending = new Subject<{ resources: typeof resources; appointments: Appointment[] }>();
    api.teamAgenda.mockReturnValue(pending);
    const html = fixture.nativeElement as HTMLElement;
    const retry = Array.from(html.querySelectorAll('button')).find((button) =>
      button.textContent?.includes('Tentar novamente'),
    )!;
    const calls = api.teamAgenda.mock.calls.length;
    retry.click();
    fixture.detectChanges();
    expect(retry.disabled).toBe(true);
    expect(retry.textContent).toContain('A atualizar…');
    retry.click();
    fixture.detectChanges();
    expect(api.teamAgenda).toHaveBeenCalledTimes(calls + 1);
    expect(html.querySelectorAll('.resource-appointment')).toHaveLength(2);
    expect(html.querySelector('[data-agenda-skeleton]')).toBeNull();
    pending.next({ resources, appointments: [first] });
    fixture.detectChanges();
    expect(html.textContent).not.toContain('A atualizar…');
    expect(html.querySelectorAll('.resource-appointment')).toHaveLength(1);
  });

  it('confirma a marcação com um aviso temporário sem inserir conteúdo acima do calendário', async () => {
    const fixture = await mount();
    fixture.componentInstance['saved']();
    fixture.detectChanges();
    expect(TestBed.inject(ToastService).toasts()).toMatchObject([
      { message: 'Marcação guardada.', tone: 'success', duration: 8000 },
    ]);
    expect((fixture.nativeElement as HTMLElement).textContent).not.toContain('Marcação guardada');
  });

  it('expõe o nome e o serviço completos no cartão compacto do dia', async () => {
    api.teamAgenda.mockReturnValue(
      of({
        resources,
        appointments: [{ ...first, endsAt: '2030-01-07T10:30:00Z' }],
      }),
    );
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    const card = html.querySelector('.resource-appointment span.truncate')!;
    expect(card.getAttribute('title')).toContain(first.patientName);
    expect(card.getAttribute('title')).toContain(first.serviceName);
  });

  it.each([401, 403, 404])(
    'limpa todos os dados quando a atualização devolve %s',
    async (status) => {
      const fixture = await mount();
      const page = fixture.componentInstance;
      api.teamAgenda.mockReturnValue(throwError(() => new HttpErrorResponse({ status })));
      page['reload']();
      fixture.detectChanges();

      expect(page['appointments']()).toEqual([]);
      expect(page['practitioners']()).toEqual([]);
      expect(page['resources']()).toEqual([]);
      expect(page['staleSince']()).toBeNull();
      expect(fixture.nativeElement.querySelector('gf-alert[tone="danger"]')).not.toBeNull();
    },
  );

  it('não conserva o quadro após uma falha transitória noutro gabinete', async () => {
    const fixture = await mount();
    api.teamAgenda.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    TestBed.inject(Session).establishmentId.set('other-clinic');
    fixture.detectChanges();

    expect(fixture.componentInstance['appointments']()).toEqual([]);
    expect(fixture.componentInstance['staleSince']()).toBeNull();
    expect(fixture.nativeElement.querySelector('gf-alert[tone="danger"]')).not.toBeNull();
  });

  it('usa dia abaixo de md para grelha, cabeçalho, passos e pedidos, restaurando a semana', async () => {
    const screen = new EventTarget();
    const original = window.matchMedia;
    window.matchMedia = vi.fn(
      (query) =>
        Object.assign(query === '(width < 768px)' ? screen : new EventTarget(), {
          matches: false,
          media: query,
        }) as MediaQueryList,
    );
    try {
      const fixture = await mount();
      const page = fixture.componentInstance;
      const html = fixture.nativeElement as HTMLElement;
      page['mode'].set('week');
      fixture.detectChanges();
      expect(api.teamAgenda).toHaveBeenLastCalledWith(
        '2030-01-07T00:00:00Z',
        '2030-01-14T00:00:00Z',
      );

      screen.dispatchEvent(Object.assign(new Event('change'), { matches: true }));
      fixture.detectChanges();
      expect(api.teamAgenda).toHaveBeenLastCalledWith(
        '2030-01-07T00:00:00Z',
        '2030-01-08T00:00:00Z',
      );
      expect(html.querySelector('[aria-label="Lista de marcações"]')).not.toBeNull();
      expect(html.querySelector('.agenda-toolbar strong')?.textContent).not.toContain('—');
      html.querySelector<HTMLButtonElement>('button[aria-label="Período seguinte"]')!.click();
      fixture.detectChanges();
      expect(api.teamAgenda).toHaveBeenLastCalledWith(
        '2030-01-08T00:00:00Z',
        '2030-01-09T00:00:00Z',
      );

      screen.dispatchEvent(Object.assign(new Event('change'), { matches: false }));
      fixture.detectChanges();
      expect(page['effectiveMode']()).toBe('week');
      expect(html.querySelector('.agenda-toolbar strong')?.textContent).toContain('—');
      expect(api.teamAgenda).toHaveBeenLastCalledWith(
        '2030-01-07T00:00:00Z',
        '2030-01-14T00:00:00Z',
      );
    } finally {
      window.matchMedia = original;
    }
  });

  it('distingue falha inicial de pesquisa vazia depois de recuperar', async () => {
    api.teamAgenda.mockReturnValue(throwError(() => new Error('rede')));
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    const search = html.querySelector<HTMLInputElement>('input[type="search"]')!;
    search.value = 'João';
    search.dispatchEvent(new Event('input'));
    // A pesquisa é confirmada após um pequeno atraso para não repintar a grelha a cada tecla.
    await new Promise((resolve) => setTimeout(resolve, 300));
    fixture.detectChanges();
    expect(html.querySelector('gf-alert[tone="danger"]')).not.toBeNull();
    expect(html.textContent).not.toContain('marcações encontradas');
    expect(html.querySelector('.resource-scroll')).toBeNull();

    api.teamAgenda.mockReturnValue(of({ resources, appointments: [] }));
    const retry = Array.from(html.querySelectorAll('button')).find(
      (button) => button.textContent?.trim() === 'Tentar novamente',
    )!;
    retry.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(html.textContent).toContain('0 marcações encontradas');
    expect(html.querySelector('.resource-scroll')).not.toBeNull();
  });

  it('não mostra marcações de outro dia quando esse dia não carrega', async () => {
    const fixture = await mount();
    api.teamAgenda.mockReturnValue(throwError(() => new Error('rede')));
    fixture.componentInstance['move'](1);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    expect(html.querySelectorAll('.resource-appointment')).toHaveLength(0);
    expect(html.querySelector('gf-alert[tone="danger"]')).not.toBeNull();
    expect(html.querySelector('.resource-scroll')).toBeNull();
  });

  it('mostra marcações simultâneas na mesma linha e em colunas distintas, também ao funcionário', async () => {
    const fixture = await mount();
    const blocks = fixture.nativeElement.querySelectorAll(
      '.resource-appointment',
    ) as NodeListOf<HTMLElement>;
    expect(blocks).toHaveLength(2);
    expect(blocks[0].style.gridRow).toBe(blocks[1].style.gridRow);
    expect(blocks[0].style.gridColumn).not.toBe(blocks[1].style.gridColumn);
    expect(fixture.nativeElement.querySelector('h1').textContent?.trim()).toBe('Agenda');
    expect(fixture.nativeElement.querySelectorAll('.resource-heading')).toHaveLength(2);
    chooseLayout(fixture.nativeElement, 'Lista');
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('thead')?.textContent ?? '').toContain(
      'Funcionário',
    );
    expect(api.appointments).not.toHaveBeenCalled();
  });

  it('deixa marcar na hora de uma marcação cancelada, que continua visível e consultável', async () => {
    const cancelled: Appointment = { ...first, id: 'old', status: 'Cancelled' };
    api.teamAgenda.mockReturnValue(of({ resources, appointments: [cancelled] }));
    api.appointment.mockReturnValue(of({ appointment: cancelled }));
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    const block = html.querySelector<HTMLElement>('.resource-appointment[data-id="old"]')!;
    expect(block.dataset['status']).toBe('Cancelled');
    // The rail at the right edge: the rest of the column is the bookable slot, not the old card.
    expect(block.style.marginLeft).toBe('calc(60% + 0.25rem)');
    expect(block.style.width).toBe('calc(40% - 0.5rem)');
    html.querySelector<HTMLButtonElement>('[aria-label="Marcar com Ana às 10:00"]')!.click();
    fixture.detectChanges();
    const editor = fixture.debugElement.query(By.directive(BookingEditor))
      .componentInstance as BookingEditor;
    expect(editor.local()).toBe('2030-01-07T10:00');
    expect(editor.initialPractitioner()).toBe('ana');
    expect(html.querySelector('.resource-appointment[data-id="old"]')).not.toBeNull();
  });

  it.each([true, false])(
    'permite marcar a qualquer hora na própria agenda sem acesso à equipa, com marcações existentes: %s',
    async (hasAppointments) => {
      TestBed.inject(Session).user.update((user) => ({
        ...user!,
        capabilities: ['Agenda.ReadOwn', 'Appointments.Manage'],
      }));
      api.appointments.mockReturnValue(of(hasAppointments ? [first] : []));
      api.practitioners.mockReturnValue(of(resources));
      const fixture = await mount();
      const html = fixture.nativeElement as HTMLElement;
      expect(api.teamAgenda).not.toHaveBeenCalled();
      expect(api.practitioners).toHaveBeenCalledTimes(api.appointments.mock.calls.length);
      expect(html.querySelector('[aria-label="Marcar com Ana às 00:00"]')).not.toBeNull();
      expect(html.querySelector('[aria-label="Marcar com Ana às 23:45"]')).not.toBeNull();
      expect(html.textContent).not.toContain('Bruno');
      expect(html.querySelectorAll('.resource-heading')).toHaveLength(1);
      expect(html.querySelector('[data-label="Funcionário"]')).toBeNull();
      expect(html.querySelector('thead')?.textContent ?? '').not.toContain('Funcionário');
      html.querySelector<HTMLButtonElement>('[aria-label="Marcar com Ana às 23:45"]')!.click();
      fixture.detectChanges();
      const editor = fixture.debugElement.query(By.directive(BookingEditor))
        .componentInstance as BookingEditor;
      expect(editor.initialPractitioner()).toBe('ana');
      expect(editor.local()).toBe('2030-01-07T23:45');
    },
  );
  it('pesquisa nome sem acentos ou telemóvel formatado e destaca o recurso correto', async () => {
    const fixture = await mount();
    const input = fixture.nativeElement.querySelector('input[type=search]') as HTMLInputElement;
    for (const query of ['joao', '912345678']) {
      chooseLayout(fixture.nativeElement, 'Grelha');
      fixture.detectChanges();
      input.value = query;
      input.dispatchEvent(new Event('input'));
      // A pesquisa é confirmada após um pequeno atraso para não repintar a grelha a cada tecla.
      await new Promise((resolve) => setTimeout(resolve, 300));
      fixture.detectChanges();
      expect(
        fixture.nativeElement.querySelectorAll('.resource-appointment.search-match'),
      ).toHaveLength(1);
      expect(
        fixture.nativeElement.querySelector('.resource-appointment.search-match').textContent,
      ).toContain('João Santos');
      chooseLayout(fixture.nativeElement, 'Lista');
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('tbody').textContent).toContain('João Santos');
      expect(fixture.nativeElement.querySelector('tbody').textContent).not.toContain('Maria');
    }
  });
  it('permite horas extra de 00:00 a 23:45 e pré-seleciona apenas o próprio funcionário', async () => {
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    expect(html.querySelector('[aria-label="Marcar com Ana às 00:00"]')).not.toBeNull();
    expect(html.querySelector('[aria-label="Marcar com Ana às 23:45"]')).not.toBeNull();
    expect(html.querySelector('[aria-label="Marcar com Bruno às 10:00"]')).toBeNull();
    html.querySelector<HTMLButtonElement>('[aria-label="Marcar com Ana às 22:30"]')!.click();
    fixture.detectChanges();
    const editor = fixture.debugElement.query(By.directive(BookingEditor))
      .componentInstance as BookingEditor;
    expect(editor.initialPractitioner()).toBe('ana');
    expect(editor.local()).toBe('2030-01-07T22:30');
  });
  it('dá um único ponto de entrada por grelha em vez de uma paragem por quarto de hora', async () => {
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    const slots = Array.from(html.querySelectorAll<HTMLButtonElement>('.slot-button'));
    expect(slots).toHaveLength(96);
    expect(slots.filter((slot) => slot.getAttribute('tabindex') === '0')).toHaveLength(1);
    expect(html.querySelector('.slot-button[tabindex="0"]')?.getAttribute('aria-label')).toBe(
      'Marcar com Ana às 08:00',
    );
  });

  it('percorre horas e profissionais com as setas, Home e End', async () => {
    TestBed.inject(Session).user.update((user) => ({
      ...user!,
      capabilities: [...(user!.capabilities ?? []), 'Agenda.ReadTeam'],
    }));
    const fixture = await mount();
    document.body.appendChild(fixture.nativeElement);
    try {
      const html = fixture.nativeElement as HTMLElement;
      const entry = html.querySelector<HTMLButtonElement>('.slot-button[tabindex="0"]')!;
      entry.focus();
      const press = (key: string) =>
        (document.activeElement as HTMLElement).dispatchEvent(
          new KeyboardEvent('keydown', { key, bubbles: true }),
        );
      expect(document.activeElement).toBe(entry);

      press('ArrowDown');
      fixture.detectChanges();
      expect((document.activeElement as HTMLElement).dataset['slot']).toBe('ana:495');

      press('ArrowRight');
      fixture.detectChanges();
      expect((document.activeElement as HTMLElement).dataset['slot']).toBe('bruno:495');
      expect(document.activeElement?.getAttribute('tabindex')).toBe('0');
      expect(html.querySelector('.slot-button[tabindex="0"]')).toBe(document.activeElement);

      press('Home');
      fixture.detectChanges();
      expect((document.activeElement as HTMLElement).dataset['slot']).toBe('bruno:0');

      press('ArrowUp');
      fixture.detectChanges();
      expect((document.activeElement as HTMLElement).dataset['slot']).toBe('bruno:0');

      press('End');
      press('ArrowUp');
      fixture.detectChanges();
      expect((document.activeElement as HTMLElement).dataset['slot']).toBe('bruno:1410');

      press('ArrowLeft');
      fixture.detectChanges();
      expect((document.activeElement as HTMLElement).dataset['slot']).toBe('ana:1410');
    } finally {
      fixture.nativeElement.remove();
      fixture.destroy();
    }
  });

  it('marca no local focado depois de navegar com o teclado', async () => {
    const fixture = await mount();
    document.body.appendChild(fixture.nativeElement);
    try {
      const entry = (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>(
        '.slot-button[tabindex="0"]',
      )!;
      entry.focus();
      entry.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
      fixture.detectChanges();
      (document.activeElement as HTMLButtonElement).click();
      fixture.detectChanges();
      const editor = fixture.debugElement.query(By.directive(BookingEditor))
        .componentInstance as BookingEditor;
      expect(editor.initialPractitioner()).toBe('ana');
      expect(editor.local()).toBe('2030-01-07T08:15');
    } finally {
      fixture.nativeElement.remove();
      fixture.destroy();
    }
  });

  it('percorre dias e horas da semana com um único Tab nas horas e acesso direto às marcações', async () => {
    const fixture = await mount();
    fixture.componentInstance['mode'].set('week');
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    try {
      const week = html.querySelector<HTMLElement>('[aria-label="Agenda semanal"]')!;
      const slots = Array.from(week.querySelectorAll<HTMLButtonElement>('.slot-button'));
      // Default week window covers 08:00–20:00 (13 hours × 7 days = 91 slots).
      expect(slots).toHaveLength(91);
      expect(slots.filter((slot) => slot.tabIndex === 0)).toHaveLength(1);
      expect(week.tabIndex).toBe(-1);
      const appointment = week.querySelector<HTMLButtonElement>('.appointment')!;
      expect(appointment.tabIndex).toBe(0);
      appointment.focus();
      expect(document.activeElement).toBe(appointment);

      const active = () => document.activeElement as HTMLButtonElement;
      const press = (key: string) => {
        const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true });
        active().dispatchEvent(event);
        fixture.detectChanges();
        expect(event.defaultPrevented).toBe(true);
      };
      slots.find((slot) => slot.tabIndex === 0)!.focus();
      expect(active().getAttribute('aria-label')).toContain('segunda-feira');
      expect(active().getAttribute('aria-label')).toContain('08:00');
      press('ArrowLeft');
      expect(active().getAttribute('aria-label')).toContain('segunda-feira');
      press('ArrowRight');
      press('ArrowDown');
      expect(active().getAttribute('aria-label')).toContain('terça-feira');
      expect(active().getAttribute('aria-label')).toContain('09:00');
      expect(slots.filter((slot) => slot.tabIndex === 0)).toEqual([active()]);
      press('Home');
      press('ArrowUp');
      expect(active().getAttribute('aria-label')).toContain('08:00');
      press('End');
      press('ArrowDown');
      expect(active().getAttribute('aria-label')).toContain('20:00');
      for (let day = 0; day < 6; day++) press('ArrowRight');
      expect(active().getAttribute('aria-label')).toContain('domingo');

      // Expanding to 24 h reveals off-hours (00:00–23:00 = 168 slots).
      const toggle24h = week.querySelector<HTMLButtonElement>('button[aria-label^="Ver 24 h"]')!;
      toggle24h.click();
      fixture.detectChanges();
      const allSlots = Array.from(week.querySelectorAll<HTMLButtonElement>('.slot-button'));
      expect(allSlots).toHaveLength(168);
      allSlots.find((slot) => slot.tabIndex === 0)!.focus();
      press('Home');
      expect(active().getAttribute('aria-label')).toContain('00:00');
      press('End');
      expect(active().getAttribute('aria-label')).toContain('23:00');

      // jsdom does not synthesize the click from Enter/Space on a native button.
      for (const key of ['Enter', ' ']) {
        const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true });
        active().dispatchEvent(event);
        expect(event.defaultPrevented).toBe(false);
      }
      active().click();
      fixture.detectChanges();
      const editor = fixture.debugElement.query(By.directive(BookingEditor))
        .componentInstance as BookingEditor;
      expect(editor.local()).toBe('2030-01-13T23:00');
      expect(editor.initialPractitioner()).toBe('ana');
    } finally {
      fixture.destroy();
    }
  });

  it('distingue perfil antigo sem funcionário de inativo, conta marcações e pinta o estado', async () => {
    api.teamAgenda.mockReturnValue(
      of({
        resources: [
          { id: 'ana', name: 'Dra. Ana Silva', active: true, linked: true },
          { id: 'bruno', name: 'Bruno Costa', active: false, linked: false },
        ],
        appointments: [first, { ...second, status: 'Cancelled' }],
      }),
    );
    const fixture = await mount();
    const headings = Array.from(
      fixture.nativeElement.querySelectorAll('.resource-heading') as NodeListOf<HTMLElement>,
    );
    expect(headings.map((h) => h.dataset['state'])).toEqual(['active', 'unlinked']);
    expect(headings[0].textContent).toContain('1 marcação');
    expect(headings[0].querySelector('.resource-avatar')!.textContent).toBe('AS');
    expect(headings[1].textContent).toContain('Sem funcionário associado');
    expect(headings[1].textContent).not.toContain('Inativo');
    // No new bookings on a profile nobody owns; its history stays visible and colored by state.
    expect(
      fixture.nativeElement.querySelector('[aria-label^="Marcar com Bruno Costa"]'),
    ).toBeNull();
    const cancelled = fixture.nativeElement.querySelector('[data-id="b"]') as HTMLElement;
    expect(cancelled.classList).toContain('status-card');
    expect(cancelled.dataset['status']).toBe('Cancelled');
    expect(cancelled.getAttribute('aria-label')).toContain('Cancelada');
  });
  it('abre um resumo do colega sem pedir os detalhes privados ou permitir mutações', async () => {
    const fixture = await mount();
    fixture.nativeElement.querySelector('[data-id="b"]').click();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('gf-dialog').textContent).toContain('Bruno');
    expect(fixture.nativeElement.querySelector('gf-appointment-detail')).toBeNull();
    expect(api.appointment).not.toHaveBeenCalled();
  });

  it('alterna grelha e lista, mostra a chegada e guarda a preferência por utilizador', async () => {
    api.teamAgenda.mockReturnValue(
      of({ resources, appointments: [{ ...first, attendance: 'Arrived' }, second] }),
    );
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    const format = '[aria-label="Formato da agenda"]';
    const list = html.querySelectorAll<HTMLButtonElement>(format + ' button')[1];
    expect(list.getAttribute('aria-pressed')).toBe('false');
    expect(html.querySelector('table')).toBeNull();

    list.click();
    fixture.detectChanges();
    expect(list.getAttribute('aria-pressed')).toBe('true');
    expect(html.querySelector('.resource-scroll')).toBeNull();
    expect(html.querySelector('table')?.textContent).toContain('Na receção · Chegou');
    expect(localStorage.getItem('gf.agenda.layout.desktop.employee')).toBe('1');

    const secondFixture = await mount();
    const pressed = (secondFixture.nativeElement as HTMLElement).querySelector(
      format + ' [aria-pressed="true"]',
    );
    expect(pressed?.textContent?.trim()).toBe('Lista');
  });
  it('ignora a preferência antiga da tabela da receção e abre a grelha no computador', async () => {
    localStorage.setItem('gf.agenda.receptionListOpen.employee', '1');
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    const pressed = html.querySelector('[aria-label="Formato da agenda"] [aria-pressed="true"]');
    expect(pressed?.textContent?.trim()).toBe('Grelha');
    expect(html.querySelector('.resource-scroll')).not.toBeNull();
  });

  it('«Ver todas» mantém a lista, retira a ligação do URL e não volta à data da ligação', async () => {
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    api.teamAgenda.mockReturnValue(
      of({ resources, appointments: [first, { ...second, status: 'Confirmed' }] }),
    );
    const fixture = await mount();
    linkTo({ date: '2030-01-08', view: 'list', status: 'unconfirmed' });
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    expect(html.querySelectorAll('tbody tr')).toHaveLength(1);
    // The reception moves to another day before seeing every appointment.
    html.querySelector<HTMLButtonElement>('[aria-label="Período seguinte"]')!.click();
    fixture.detectChanges();
    Array.from(html.querySelectorAll<HTMLButtonElement>('button'))
      .find((button) => button.textContent?.trim() === 'Ver todas')!
      .click();
    expect(navigate).toHaveBeenCalledWith([], {
      relativeTo: route,
      queryParams: { status: null, view: null, requests: null, date: null },
      queryParamsHandling: 'merge',
      replaceUrl: true,
    });
    linkTo({});
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(html.querySelector<HTMLInputElement>('input[type=date]')?.value).toBe('2030-01-09');
    expect(html.querySelectorAll('tbody tr')).toHaveLength(2);
    expect(localStorage.getItem('gf.agenda.layout.desktop.employee')).toBeNull();

    // The same link from Today applies again.
    linkTo({ date: '2030-01-08', view: 'list', status: 'unconfirmed' });
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(html.querySelector<HTMLInputElement>('input[type=date]')?.value).toBe('2030-01-08');
    expect(html.querySelectorAll('tbody tr')).toHaveLength(1);
  });

  it('retira a ligação do URL ao mudar de formato e ao fechar os pedidos', async () => {
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = await mount();
    linkTo({ date: '2030-01-08', view: 'list', requests: 'open' });
    fixture.detectChanges();
    chooseLayout(fixture.nativeElement, 'Grelha');
    expect(navigate).toHaveBeenLastCalledWith([], {
      relativeTo: route,
      queryParams: { status: null, view: null, requests: null, date: null },
      queryParamsHandling: 'merge',
      replaceUrl: true,
    });
    navigate.mockClear();
    fixture.componentInstance['requestsClosed']();
    expect(navigate).toHaveBeenCalledWith([], {
      relativeTo: route,
      queryParams: { requests: null, date: null },
      queryParamsHandling: 'merge',
      replaceUrl: true,
    });
    navigate.mockClear();
    linkTo({});
    chooseLayout(fixture.nativeElement, 'Lista');
    expect(navigate).not.toHaveBeenCalled();
  });

  it('abre a semana habitual nas 08:00 e não na meia-noite', async () => {
    vi.spyOn(HTMLElement.prototype, 'offsetTop', 'get').mockImplementation(function (
      this: HTMLElement,
    ) {
      return this.dataset['weekHour'] ? 48 + Number(this.dataset['weekHour']) * 56 : 0;
    });
    vi.spyOn(HTMLElement.prototype, 'offsetHeight', 'get').mockImplementation(function (
      this: HTMLElement,
    ) {
      return this.classList.contains('week-heading') ? 48 : 0;
    });
    const fixture = await mount();
    fixture.componentInstance['mode'].set('week');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    const hours = Array.from(html.querySelectorAll<HTMLElement>('[data-week-hour]'));
    expect(hours[0].dataset['weekHour']).toBe('8');
    expect(hours.at(-1)?.dataset['weekHour']).toBe('20');
    expect(html.querySelector<HTMLElement>('.calendar-scroll')?.scrollTop).toBe(8 * 56);
  });

  it('mantém a posição de leitura da grelha quando a agenda se atualiza', async () => {
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    const grid = html.querySelector<HTMLElement>('.resource-scroll')!;
    grid.scrollTop = 1000;
    const loads = api.teamAgenda.mock.calls.length;
    fixture.componentInstance['reload']();
    fixture.componentInstance['pollTick'].update((value: number) => value + 1);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.teamAgenda).toHaveBeenCalledTimes(loads + 1);
    expect(html.querySelector('.resource-scroll')).toBe(grid);
    expect(grid.scrollTop).toBe(1000);
  });

  it('posiciona a grelha do dia na hora e coluna do primeiro resultado da pesquisa', async () => {
    vi.spyOn(HTMLElement.prototype, 'offsetWidth', 'get').mockImplementation(function (
      this: HTMLElement,
    ) {
      return this.classList.contains('resource-heading') ? 240 : 0;
    });
    // 10:15 tells the search position (quarter-hour) apart from the opening position (full hour).
    const quarterPast = {
      ...second,
      startsAt: '2030-01-07T10:15:00Z',
      endsAt: '2030-01-07T11:00:00Z',
    };
    api.teamAgenda.mockReturnValue(of({ resources, appointments: [first, quarterPast] }));
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    const grid = html.querySelector<HTMLElement>('.resource-scroll')!;
    const input = html.querySelector<HTMLInputElement>('input[type=search]')!;

    // Fake timers only around the search debounce, so the rest of the mount runs on real time.
    vi.useFakeTimers();
    try {
      input.value = 'Maria';
      input.dispatchEvent(new Event('input'));
      await vi.advanceTimersByTimeAsync(300);
    } finally {
      vi.useRealTimers();
    }
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    // 10:15 -> 41 quartos de hora * 1.75rem * 16px; Bruno é a 2.ª coluna (índice 1 * 240px).
    expect(grid.scrollTop).toBe(41 * 1.75 * 16);
    expect(grid.scrollLeft).toBe(240);
  });

  it('suporta atalhos de teclado (D/W, G/L, J/K, /) e ignora teclas dentro de campos de texto', async () => {
    const fixture = await mount();
    const html = fixture.nativeElement as HTMLElement;
    const press = (key: string, target: EventTarget = document) => {
      target.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true }));
      fixture.detectChanges();
    };

    press('w');
    expect(html.querySelector('.calendar.week')).not.toBeNull();

    press('d');
    expect(html.querySelector('.resource-grid')).not.toBeNull();

    press('l');
    expect(html.querySelector('table[gfTable]')).not.toBeNull();

    press('g');
    expect(html.querySelector('.resource-grid')).not.toBeNull();

    const dateBefore = html.querySelector<HTMLInputElement>('input[type=date]')!.value;
    press('j');
    expect(html.querySelector<HTMLInputElement>('input[type=date]')!.value).not.toBe(dateBefore);
    press('k');
    expect(html.querySelector<HTMLInputElement>('input[type=date]')!.value).toBe(dateBefore);

    const searchInput = html.querySelector<HTMLInputElement>('input[type=search]')!;
    press('/');
    expect(document.activeElement).toBe(searchInput);

    // Typing inside the search input must not trigger agenda shortcuts.
    press('w', searchInput);
    expect(html.querySelector('.calendar.week')).toBeNull();
  });
});
