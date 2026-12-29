import { ComponentFixture, TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Patient, Service } from '../../core/models';
import { BookingEditor } from './booking-editor';
import { Session } from '../../core/auth';
import { ReloadProtection } from '../../core/app-update';
import { ToastService } from '../../shared/ui/toast';

describe('Criar cliente durante uma marcação', () => {
  let fixture: ComponentFixture<BookingEditor>;
  let created: Subject<Patient>;
  let booked: Subject<unknown>;
  const patient: Patient = {
    id: 'new-patient',
    name: 'Maria de demonstração',
    email: null,
    phone: 'Contacto fictício',
    taxNumber: null,
    active: true,
  };
  const api = {
    services: vi.fn(),
    practitioners: vi.fn(),
    patients: vi.fn(),
    bookingPatients: vi.fn(),
    createPatient: vi.fn(),
    book: vi.fn(),
  };

  beforeEach(() => {
    created = new Subject<Patient>();
    booked = new Subject<unknown>();
    api.services.mockReturnValue(
      of([{ id: 'service', name: 'Consulta', active: true, durationMinutes: 45, price: 40 }]),
    );
    api.practitioners.mockReturnValue(
      of([{ id: 'practitioner', name: 'Profissional', active: true }]),
    );
    api.patients.mockReturnValue(of([]));
    api.bookingPatients.mockReturnValue(of([patient]));
    api.createPatient.mockReturnValue(created);
    api.book.mockReturnValue(booked);
    // These tests cover the form flow, independently of native dialog support in jsdom.
    TestBed.configureTestingModule({
      imports: [BookingEditor],
      providers: [provideRouter([]), { provide: ClinicApi, useValue: api }],
    });
    TestBed.inject(Session).user.set({
      id: 'leader',
      name: 'Leader',
      roles: ['Admin'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
      capabilities: ['Agenda.ReadTeam', 'Appointments.Manage', 'Patients.Manage'],
    });
  });

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
    vi.clearAllMocks();
  });

  function mount(initialPatient?: Patient, initialPractitioner?: string): void {
    fixture = TestBed.createComponent(BookingEditor);
    fixture.componentRef.setInput('local', '2026-11-10T14:30');
    if (initialPatient) fixture.componentRef.setInput('initialPatient', initialPatient);
    if (initialPractitioner)
      fixture.componentRef.setInput('initialPractitioner', initialPractitioner);
    fixture.detectChanges();
  }

  function input(name: string): HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement {
    const element = fixture.nativeElement.querySelector(`[formcontrolname="${name}"]`);
    expect(element).not.toBeNull();
    return element;
  }

  function fill(name: string, value: string): void {
    const element = input(name);
    element.value = value;
    element.dispatchEvent(new Event(element.tagName === 'SELECT' ? 'change' : 'input'));
    fixture.detectChanges();
  }

  function click(label: string): void {
    const button = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('button'),
    ).find((element) => element.textContent?.includes(label));
    expect(button).toBeDefined();
    button!.click();
    fixture.detectChanges();
  }

  function fillBooking(): void {
    fill('serviceId', 'service');
    fill('practitionerId', 'practitioner');
    fill('durationMinutes', '50');
    fill('expectedPrice', '52.5');
    fill('administrativeNotes', 'Prefere contacto por email.');
  }

  it('mantém os resultados anteriores visíveis enquanto procura outro cliente', async () => {
    vi.useFakeTimers();
    try {
      const next = new Subject<Patient[]>();
      api.patients.mockReturnValueOnce(of([patient])).mockReturnValueOnce(next);
      mount();
      const root = fixture.nativeElement as HTMLElement;
      const search = root.querySelector<HTMLInputElement>('input[type="search"]')!;
      search.value = 'Maria';
      search.dispatchEvent(new Event('input'));
      await vi.advanceTimersByTimeAsync(250);
      fixture.detectChanges();
      const results = root.querySelector('[aria-label="Resultados da pesquisa"]')!;
      expect(results.textContent).toContain(patient.name);

      search.value = 'Joana';
      search.dispatchEvent(new Event('input'));
      fixture.detectChanges();
      expect(root.querySelector('[aria-label="Resultados da pesquisa"]')).toBe(results);
      expect(results.textContent).toContain(patient.name);
      expect(root.textContent).toContain('A procurar…');

      await vi.advanceTimersByTimeAsync(250);
      next.next([{ ...patient, id: 'other', name: 'Joana de demonstração' }]);
      fixture.detectChanges();
      expect(results.textContent).toContain('Joana de demonstração');
      expect(results.textContent).not.toContain(patient.name);
    } finally {
      vi.useRealTimers();
    }
  });

  it('CX-104 conserva o pedido original após timeout e só o confirma por ação explícita', async () => {
    mount(patient, 'practitioner');
    const editor = fixture.componentInstance;
    editor['form'].controls.serviceId.setValue('service');
    api.book.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })));
    await editor.submit();
    fixture.detectChanges();
    const original = api.book.mock.calls[0];
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Não foi possível confirmar se a marcação ficou gravada.');
    expect(root.querySelector<HTMLFieldSetElement>('fieldset')?.disabled).toBe(true);
    editor['form'].controls.startsAt.setValue('2026-11-10T16:30');
    await editor.submit();
    expect(api.book).toHaveBeenCalledOnce();
    api.book.mockReturnValueOnce(of({ id: 'existing' }));
    Array.from(root.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Confirmar envio'))!
      .click();
    await fixture.whenStable();
    expect(api.book.mock.calls[1]).toEqual(original);
  });

  it('CX-104 permite fechar e verificar na agenda após falhas repetidas sem reenviar', async () => {
    mount(patient, 'practitioner');
    const closed = vi.spyOn(fixture.componentInstance.closed, 'emit');
    fixture.componentInstance['form'].controls.serviceId.setValue('service');
    api.book.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    await fixture.componentInstance.submit();
    await fixture.componentInstance['confirmPendingBooking']();
    fixture.detectChanges();
    expect(api.book.mock.calls[1]).toEqual(api.book.mock.calls[0]);
    click('Fechar e verificar na agenda');
    expect(closed).toHaveBeenCalledOnce();
    expect(api.book).toHaveBeenCalledTimes(2);
    expect(TestBed.inject(ToastService).toasts()[0]?.message).toContain(
      'A marcação pode já estar gravada.',
    );
  });

  it('CX-119 esconde a configuração à Receção mesmo com Patients.Manage', () => {
    api.services.mockReturnValue(of([]));
    TestBed.inject(Session).user.update((user) => ({
      ...user!,
      roles: ['Reception'],
      capabilities: ['Agenda.ReadTeam', 'Appointments.Manage', 'Patients.Manage'],
    }));
    mount();
    expect(fixture.nativeElement.textContent).toContain('É necessário configurar');
    expect(fixture.nativeElement.textContent).not.toContain('Abrir configuração');
    TestBed.inject(Session).user.update((user) => ({ ...user!, roles: ['Admin'] }));
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Abrir configuração');
  });

  it('Enter na pesquisa não tenta submeter o formulário de marcação', () => {
    mount();
    const search = (fixture.nativeElement as HTMLElement).querySelector('input[type="search"]')!;
    const enter = new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true });
    search.dispatchEvent(enter);
    fixture.detectChanges();
    expect(enter.defaultPrevented).toBe(true);
    expect(search.getAttribute('enterkeyhint')).toBe('search');
    expect(search.hasAttribute('aria-invalid')).toBe(false);
    expect(api.book).not.toHaveBeenCalled();
  });

  it('só apresenta resultados de clientes depois de escrever na pesquisa', async () => {
    api.patients.mockReturnValue(of([patient]));
    mount();
    const html = fixture.nativeElement as HTMLElement;
    expect(html.querySelector('.patient-options')).toBeNull();
    expect(html.textContent).not.toContain('A procurar clientes');
    expect(html.textContent).not.toContain('Nenhum cliente encontrado');

    const search = html.querySelector<HTMLInputElement>('input[type="search"]')!;
    search.value = 'Maria';
    search.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    await vi.waitFor(() => expect(api.patients).toHaveBeenCalledWith('Maria'));
    fixture.detectChanges();
    expect(html.querySelector('.patient-options')?.textContent).toContain(patient.name);
  });

  it('lembra ao profissional que a pesquisa de clientes exige dois caracteres', () => {
    TestBed.inject(Session).user.set({
      id: 'employee',
      name: 'Employee',
      roles: ['Practitioner'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
      practitionerId: 'practitioner',
      capabilities: ['Agenda.ReadOwn', 'Appointments.Manage'],
    });
    mount();
    const html = fixture.nativeElement as HTMLElement;
    expect(html.textContent).toContain('Pesquise pelo menos dois caracteres');
    expect(html.querySelector('.patient-options')).toBeNull();
  });

  it('foca a pesquisa se faltar paciente e associa a mensagem de seleção ao campo', () => {
    mount();
    click('Guardar marcação');
    const html = fixture.nativeElement as HTMLElement;
    const search = html.querySelector('input[type="search"]')!;
    expect(search.getAttribute('aria-invalid')).toBe('true');
    const message = html.querySelector('#' + search.getAttribute('aria-describedby'))!;
    expect(message.textContent).toContain('Selecione um cliente');
    expect(message.hasAttribute('role')).toBe(false);
    expect(document.activeElement).toBe(search);
    expect(api.book).not.toHaveBeenCalled();
  });

  it('liga os erros aos campos e foca o primeiro inválido depois de escolher paciente', () => {
    mount(patient);
    fill('durationMinutes', '4');
    click('Guardar marcação');
    const html = fixture.nativeElement as HTMLElement;
    const service = input('serviceId');
    const duration = input('durationMinutes');
    const serviceError = service.getAttribute('aria-describedby');
    const durationError = duration.getAttribute('aria-describedby');
    expect(serviceError).not.toBe(durationError);
    expect(html.querySelector('#' + serviceError)?.textContent).toContain('Selecione um serviço');
    expect(html.querySelector('#' + durationError)?.textContent).toContain('entre 5 e 480');
    expect(service.getAttribute('aria-invalid')).toBe('true');
    expect(duration.getAttribute('aria-invalid')).toBe('true');
    expect(document.activeElement).toBe(service);
    fill('serviceId', 'service');
    expect(service.hasAttribute('aria-invalid')).toBe(false);
    expect(service.hasAttribute('aria-describedby')).toBe(false);
    expect(api.book).not.toHaveBeenCalled();
  });

  it('preenche duração e preço com o serviço inicial quando os catálogos chegam de imediato', () => {
    api.services.mockReturnValue(
      of([{ id: 'service', name: 'Consulta', active: true, durationMinutes: 30, price: 40 }]),
    );
    fixture = TestBed.createComponent(BookingEditor);
    fixture.componentRef.setInput('local', '2026-11-10T14:30');
    fixture.componentRef.setInput('initialPatient', patient);
    fixture.componentRef.setInput('initialService', 'service');
    fixture.detectChanges();

    expect(input('serviceId').value).toBe('service');
    expect(input('durationMinutes').value).toBe('30');
    expect(input('expectedPrice').value).toBe('40');
  });

  it('associa à data uma hora que não existe na mudança da hora', () => {
    mount(patient);
    fill('serviceId', 'service');
    fill('practitionerId', 'practitioner');
    fill('startsAt', '2026-03-29T01:30');
    click('Guardar marcação');
    const date = input('startsAt');
    const html = fixture.nativeElement as HTMLElement;
    expect(date.getAttribute('aria-invalid')).toBe('true');
    expect(html.querySelector('#' + date.getAttribute('aria-describedby'))?.textContent).toContain(
      'mudança da hora',
    );
    expect(document.activeElement).toBe(date);
    expect(api.book).not.toHaveBeenCalled();
    fill('startsAt', '2026-03-29T02:30');
    expect(date.hasAttribute('aria-invalid')).toBe(false);
  });

  it('distingue erro de vazio e repete a pesquisa com o mesmo nome', async () => {
    api.patients.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })));
    mount();
    const search = fixture.nativeElement.querySelector('input[type="search"]')!;
    search.value = 'Maria';
    search.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('[role="status"]')?.textContent).toContain(
      'A procurar…',
    );
    await vi.waitFor(() => expect(api.patients).toHaveBeenCalledWith('Maria'));
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).not.toContain('Nenhum cliente encontrado');
    click('Tentar novamente');
    await vi.waitFor(() => expect(api.patients).toHaveBeenCalledTimes(2));
    fixture.detectChanges();
    expect(api.patients).toHaveBeenLastCalledWith('Maria');
    expect(fixture.nativeElement.textContent).toContain('Nenhum cliente encontrado');
  });

  it('protege o rascunho e só abre a pesquisa ao alterar o paciente', () => {
    mount(patient);
    expect(fixture.nativeElement.querySelector('input[type=search]')).toBeNull();
    fillBooking();
    const closed = vi.spyOn(fixture.componentInstance.closed, 'emit');
    click('Cancelar');
    click('Continuar a editar');
    expect(input('expectedPrice').value).toBe('52.5');
    click('Alterar');
    expect(fixture.nativeElement.querySelector('input[type=search]')).not.toBeNull();
    click('Cancelar');
    expect(closed).not.toHaveBeenCalled();
    const discard = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('button'),
    ).find((button) => button.textContent?.includes('Descartar marcação'))!;
    expect(discard.classList).toContain('bg-danger-soft');
    click('Descartar marcação');
    expect(closed).toHaveBeenCalledOnce();
  });

  it.each(['services', 'practitioners'] as const)(
    'distingue falha de %s de configuração vazia e mantém a saída acessível',
    (catalog) => {
      api[catalog].mockReturnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
      mount(patient);
      const content = fixture.nativeElement as HTMLElement;
      expect(content.textContent).toContain(
        'Não foi possível carregar os serviços e profissionais.',
      );
      expect(content.textContent).not.toContain('É necessário configurar');
      expect(content.querySelector('form')).toBeNull();
      expect(content.querySelector('a[href="/configuracao"]')).toBeNull();
      const closed = vi.spyOn(fixture.componentInstance.closed, 'emit');
      click('Cancelar');
      expect(closed).toHaveBeenCalledOnce();
    },
  );

  it('repete só os catálogos e preserva paciente, hora e profissional iniciais', async () => {
    api.services.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })));
    fixture = TestBed.createComponent(BookingEditor);
    fixture.componentRef.setInput('local', '2026-11-10T14:30');
    fixture.componentRef.setInput('initialPatient', patient);
    fixture.componentRef.setInput('initialPractitioner', 'practitioner');
    fixture.detectChanges();
    await vi.waitFor(() => expect(api.patients).toHaveBeenCalledOnce());
    click('Tentar novamente');
    expect(api.services).toHaveBeenCalledTimes(2);
    expect(api.practitioners).toHaveBeenCalledTimes(2);
    expect(input('startsAt').value).toBe('2026-11-10T14:30');
    expect(input('practitionerId').value).toBe('practitioner');
    expect(fixture.nativeElement.querySelector('.selected-patient').textContent).toContain(
      patient.name,
    );
    fill('serviceId', 'service');
    expect(input('durationMinutes').value).toBe('45');
    const patches = vi.spyOn(fixture.componentInstance['form'], 'patchValue');
    fill('serviceId', '');
    fill('serviceId', 'service');
    expect(patches).toHaveBeenCalledOnce();
    await new Promise((resolve) => setTimeout(resolve, 300));
    expect(api.patients).toHaveBeenCalledOnce();
    expect(api.book).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).not.toContain('Não foi possível carregar');
  });

  it.each(['services', 'practitioners'] as const)(
    'só anuncia configuração vazia após leitura bem-sucedida de %s',
    (catalog) => {
      api[catalog].mockReturnValue(of([]));
      mount(patient);
      expect(fixture.nativeElement.textContent).toContain('É necessário configurar');
      expect(fixture.nativeElement.textContent).toContain('Peça ao líder da empresa.');
      expect(fixture.nativeElement.querySelector('form')).toBeNull();
      expect(fixture.nativeElement.textContent).not.toContain('Tentar novamente');
      expect(fixture.nativeElement.querySelector('a[href="/configuracao"]')).not.toBeNull();
    },
  );

  it.each(['loading', 'error'] as const)(
    'bloqueia submit durante %s dos catálogos',
    async (state) => {
      api.book.mockReturnValue(of({}));
      api.services.mockReturnValue(
        state === 'loading'
          ? new Subject<Service[]>()
          : throwError(() => new HttpErrorResponse({ status: 503 })),
      );
      mount(patient);
      fixture.componentInstance['form'].patchValue({
        serviceId: 'service',
        practitionerId: 'practitioner',
      });
      await fixture.componentInstance.submit();
      expect(api.book).not.toHaveBeenCalled();
      expect(fixture.componentInstance['error']()).toBe('');
    },
  );

  it('indica o intervalo fixo no aviso de hora e inclui as 08:00 e 20:00', () => {
    mount(patient);
    for (const [time, warning] of [
      ['07:59', true],
      ['08:00', false],
      ['20:00', false],
      ['20:01', true],
    ] as const) {
      fill('startsAt', `2026-11-10T${time}`);
      expect(
        fixture.nativeElement.textContent.includes('antes das 08:00 ou depois das 20:00'),
      ).toBe(warning);
    }
  });

  it('apresenta os campos de texto e seleção com o tamanho de campo do produto', () => {
    mount(patient);
    for (const name of [
      'serviceId',
      'startsAt',
      'practitionerId',
      'durationMinutes',
      'expectedPrice',
      'administrativeNotes',
    ]) {
      expect(input(name).classList).toContain('text-base');
    }
    expect(fixture.nativeElement.querySelector('[data-booking-skeleton]')).toBeNull();
    const primaries = Array.from(
      fixture.nativeElement.querySelectorAll('button[gfButton]') as NodeListOf<HTMLButtonElement>,
    ).filter((b) => !b.closest('[hidden]') && b.classList.contains('bg-brand-700'));
    expect(primaries.map((b) => b.textContent?.trim())).toEqual(['Guardar marcação']);
  });

  it('não anuncia vazio nem mostra formulário enquanto falta concluir uma leitura', () => {
    const services = new Subject<Service[]>();
    api.services.mockReturnValue(services);
    api.practitioners.mockReturnValue(of([]));
    mount(patient);
    expect(fixture.nativeElement.textContent).toContain('A preparar a marcação');
    const status = fixture.nativeElement.querySelector('p[role="status"]') as HTMLElement;
    expect(status.classList).toContain('sr-only');
    expect(fixture.nativeElement.querySelector('[data-booking-skeleton]')).not.toBeNull();
    expect(fixture.nativeElement.textContent).not.toContain('É necessário configurar');
    expect(fixture.nativeElement.querySelector('form')).toBeNull();
    const closed = vi.spyOn(fixture.componentInstance.closed, 'emit');
    click('Cancelar');
    expect(closed).toHaveBeenCalledOnce();
    services.next([]);
    services.complete();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('É necessário configurar');
  });

  it.each([false, true])('cancela leitura pendente ao destruir, incluindo retry=%s', (retry) => {
    const services = new Subject<Service[]>();
    api.services.mockReturnValue(services);
    if (retry)
      api.services.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })));
    mount(patient);
    if (retry) click('Tentar novamente');
    expect(services.observed).toBe(true);
    fixture.destroy();
    expect(services.observed).toBe(false);
    services.next([{ id: 'late', name: 'Tardio', active: true, durationMinutes: 45, price: 40 }]);
    services.complete();
    expect(fixture.componentInstance['services']()).toEqual([]);
    expect(api.book).not.toHaveBeenCalled();
  });

  it('regressa com o novo paciente selecionado e conserva o rascunho antes de guardar a marcação', async () => {
    mount();
    const saved = vi.spyOn(fixture.componentInstance.saved, 'emit');
    fillBooking();
    const search = fixture.nativeElement.querySelector('input[type="search"]');
    search.value = patient.name;
    search.dispatchEvent(new Event('input'));
    click('Novo cliente');
    expect(input('name').value).toBe(patient.name);
    fill('phone', patient.phone!);
    click('Criar cliente');
    expect(api.createPatient).toHaveBeenCalledExactlyOnceWith({
      name: patient.name,
      email: null,
      phone: patient.phone,
      taxNumber: null,
    });
    expect(api.book).not.toHaveBeenCalled();
    created.next(patient);
    await Promise.resolve();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.selected-patient').textContent).toContain(
      patient.name,
    );
    expect(input('serviceId').value).toBe('service');
    expect(input('practitionerId').value).toBe('practitioner');
    expect(input('startsAt').value).toBe('2026-11-10T14:30');
    expect(input('durationMinutes').value).toBe('50');
    expect(input('expectedPrice').value).toBe('52.5');
    expect(input('administrativeNotes').value).toBe('Prefere contacto por email.');
    expect(saved).not.toHaveBeenCalled();
    click('Guardar marcação');
    expect(api.book).toHaveBeenCalledWith(
      expect.objectContaining({
        patientId: patient.id,
        serviceId: 'service',
        practitionerId: 'practitioner',
        startsAt: '2026-11-10T14:30:00Z',
        durationMinutes: 50,
        expectedPrice: 52.5,
      }),
      expect.any(String),
    );
    booked.next({});
    await Promise.resolve();
    expect(saved).toHaveBeenCalledOnce();
  });

  it('permite voltar sem criar e preserva o paciente e os campos anteriores', () => {
    mount(patient);
    fillBooking();
    const closed = vi.spyOn(fixture.componentInstance.closed, 'emit');
    click('Novo cliente');
    click('Voltar à marcação');
    expect(fixture.nativeElement.querySelector('.selected-patient').textContent).toContain(
      patient.name,
    );
    expect(input('durationMinutes').value).toBe('50');
    expect(input('administrativeNotes').value).toBe('Prefere contacto por email.');
    expect(api.createPatient).not.toHaveBeenCalled();
    expect(api.book).not.toHaveBeenCalled();
    expect(closed).not.toHaveBeenCalled();
  });

  it('permite ao funcionário marcar na própria agenda com pesquisa limitada de pacientes e criar nova ficha', async () => {
    TestBed.inject(Session).user.set({
      id: 'employee',
      name: 'Employee',
      roles: ['Practitioner'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
      practitionerId: 'practitioner',
      capabilities: ['Agenda.ReadOwn', 'Appointments.Manage'],
    });
    mount(patient);
    expect(fixture.nativeElement.querySelector('.patient-create')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('a[href="/configuracao"]')).toBeNull();
    await vi.waitFor(() => expect(api.bookingPatients).toHaveBeenCalled());
    expect(api.patients).not.toHaveBeenCalled();
    fillBooking();
    click('Guardar marcação');
    expect(api.book.mock.calls[0][0]).toMatchObject({
      practitionerId: 'practitioner',
      patientId: patient.id,
    });
  });

  it('permite ao funcionário criar um novo paciente diretamente na marcação', async () => {
    TestBed.inject(Session).user.set({
      id: 'employee',
      name: 'Employee',
      roles: ['Practitioner'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
      practitionerId: 'practitioner',
      capabilities: ['Agenda.ReadOwn', 'Appointments.Manage'],
    });
    mount();
    click('Novo cliente');
    fill('name', 'Novo Paciente Criado Pelo Funcionario');
    fill('phone', '912345678');
    click('Criar cliente');
    expect(api.createPatient).toHaveBeenCalledWith({
      name: 'Novo Paciente Criado Pelo Funcionario',
      email: null,
      phone: '+351912345678',
      taxNumber: null,
    });
    created.next({
      id: 'emp-patient',
      name: 'Novo Paciente Criado Pelo Funcionario',
      email: null,
      phone: '+351912345678',
      taxNumber: null,
      active: true,
    });
    await Promise.resolve();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.selected-patient').textContent).toContain(
      'Novo Paciente Criado Pelo Funcionario',
    );
  });

  it('mantém a ficha aberta se a criação falhar, sem criar uma marcação', async () => {
    mount();
    fillBooking();
    click('Novo cliente');
    fill('name', patient.name);
    click('Criar cliente');
    created.error(new HttpErrorResponse({ status: 503 }));
    await Promise.resolve();
    fixture.detectChanges();
    expect(input('name').value).toBe(patient.name);
    expect(fixture.nativeElement.querySelector('[role="alert"]').textContent).toContain(
      'temporariamente indisponível',
    );
    expect(api.book).not.toHaveBeenCalled();
    click('Voltar à marcação');
    expect(fixture.nativeElement.textContent).toContain('Descartar cliente?');
    click('Descartar e fechar');
    expect(input('durationMinutes').value).toBe('50');
  });

  function machineCatalog(): void {
    api.services.mockReturnValue(
      of([
        { id: 'service', name: 'Consulta', active: true, durationMinutes: 45, price: 40 },
        {
          id: 'machine',
          name: 'Laser',
          active: true,
          durationMinutes: 20,
          price: 30,
          occupiesPractitioner: false,
        },
      ]),
    );
    api.practitioners.mockReturnValue(
      of([
        { id: 'p1', name: 'Ana', active: true },
        { id: 'p2', name: 'Bruno', active: true },
      ]),
    );
  }

  it('recolhe Mais opções, mostra o aviso de hora e preenche duração e preço sem escolher um profissional', () => {
    machineCatalog();
    mount(patient);
    const html = fixture.nativeElement as HTMLElement;
    const more = html.querySelector<HTMLElement>('#booking-more-options')!;
    expect(more.hidden).toBe(true);
    expect(html.textContent).not.toContain('antes das 08:00 ou depois das 20:00');
    // Before a service is chosen the toggle shows no made-up duration or price.
    expect(html.textContent).not.toMatch(/\d+ min · /);

    fill('serviceId', 'machine');
    expect(input('practitionerId').value).toBe('');
    expect(input('durationMinutes').value).toBe('20');
    expect(input('expectedPrice').value).toBe('30');
    expect(html.textContent?.replace(/\s+/g, ' ')).toContain('20 min · 30,00 €');

    // Outside 08:00–20:00 reveals the overtime note.
    fill('startsAt', '2026-11-10T21:30');
    expect(html.textContent).toContain('antes das 08:00 ou depois das 20:00');

    // Toggle "Mais opções" opens the collapsible section.
    click('Mais opções');
    expect(more.hidden).toBe(false);
  });

  it('limpa o próprio profissional pré-selecionado quando o serviço passa a ocupá-lo', () => {
    machineCatalog();
    const session = TestBed.inject(Session);
    session.user.update((user) => ({ ...user!, practitionerId: 'p2' }));
    mount(patient);

    fill('serviceId', 'machine');
    expect(input('practitionerId').value).toBe('p2');
    fill('serviceId', 'service');
    expect(input('practitionerId').value).toBe('');

    fill('serviceId', 'machine');
    fill('practitionerId', 'p1');
    fill('serviceId', 'service');
    expect(input('practitionerId').value).toBe('p1');
  });

  it('mantém o profissional da vaga escolhida ao mudar de serviço', () => {
    machineCatalog();
    const session = TestBed.inject(Session);
    session.user.update((user) => ({ ...user!, practitionerId: 'p1' }));
    mount(patient, 'p2');

    fill('serviceId', 'machine');
    expect(input('practitionerId').value).toBe('p2');
    fill('serviceId', 'service');
    expect(input('practitionerId').value).toBe('p2');
  });

  it('mostra aviso ao recusar sair com gravação ou marcação pendente e fecha o diálogo se a navegação cancelar', async () => {
    mount(patient);
    const toast = TestBed.inject(ToastService);
    const show = vi.spyOn(toast, 'show');

    // Navigation cancelled while discard dialog is open closes the dialog cleanly.
    const sub = fixture.componentInstance.requestLeaveConfirmation().subscribe();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Descartar a marcação?');
    sub.unsubscribe();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).not.toContain('Descartar a marcação?');

    // Busy refusal shows a short toast instead of failing silently.
    const pendingBook = new Subject<unknown>();
    api.book.mockReturnValueOnce(pendingBook);
    fill('serviceId', 'service');
    fill('practitionerId', 'practitioner');
    const submitting = fixture.componentInstance.submit();
    fixture.detectChanges();
    let allowed: boolean | undefined;
    fixture.componentInstance.requestLeaveConfirmation().subscribe((v) => (allowed = v));
    expect(allowed).toBe(false);
    expect(show).toHaveBeenCalledWith('Aguarde o fim da gravação', { duration: 4000 });

    // Uncertain pendingBooking also shows a toast instead of failing silently.
    show.mockClear();
    pendingBook.error(new HttpErrorResponse({ status: 0 }));
    await submitting;
    fixture.detectChanges();
    fixture.componentInstance.requestLeaveConfirmation().subscribe((v) => (allowed = v));
    expect(allowed).toBe(false);
    expect(show).toHaveBeenCalledWith('Confirme ou feche a marcação pendente antes de sair', {
      duration: 4000,
    });
  });

  it('bloqueia a atualização da app enquanto o rascunho está sujo e liberta ao destruir', () => {
    mount(patient, 'practitioner');
    const protection = TestBed.inject(ReloadProtection);
    expect(protection.blocked()).toBe(false);
    fill('expectedPrice', '55');
    expect(protection.blocked()).toBe(true);
    fixture.destroy();
    expect(protection.blocked()).toBe(false);
  });

  it('bloqueia a atualização da app enquanto existe uma marcação por confirmar', async () => {
    mount(patient, 'practitioner');
    const editor = fixture.componentInstance;
    editor['form'].controls.serviceId.setValue('service');
    api.book.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })));
    await editor.submit();
    editor['form'].reset();
    fixture.detectChanges();
    expect(editor['pendingBooking']()).not.toBeNull();
    expect(TestBed.inject(ReloadProtection).blocked()).toBe(true);
  });

  it('não emite saved quando a marcação resolve depois de o editor ser destruído', async () => {
    mount(patient, 'practitioner');
    const editor = fixture.componentInstance;
    const saved = vi.spyOn(editor.saved, 'emit');
    editor['form'].controls.serviceId.setValue('service');
    const pendingBook = new Subject<unknown>();
    api.book.mockReturnValueOnce(pendingBook);
    const submitting = editor.submit();
    fixture.destroy();
    pendingBook.next({});
    pendingBook.complete();
    await submitting;
    expect(saved).not.toHaveBeenCalled();
    expect(editor['pendingBooking']()).toBeNull();
  });

  it('ignora a resposta de marcação depois de mudar o contexto', async () => {
    mount(patient, 'practitioner');
    const editor = fixture.componentInstance;
    const saved = vi.spyOn(editor.saved, 'emit');
    editor['form'].controls.serviceId.setValue('service');
    const pendingBook = new Subject<unknown>();
    api.book.mockReturnValueOnce(pendingBook);
    const submitting = editor.submit();
    TestBed.inject(Session).bumpContextEpoch();
    pendingBook.error(new HttpErrorResponse({ status: 0 }));
    await submitting;
    expect(saved).not.toHaveBeenCalled();
    expect(editor['pendingBooking']()).toBeNull();
    expect(editor['error']()).toBe('');
  });
});
