import { ComponentFixture, TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { of, Subject } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Patient } from '../../core/models';
import { Dialog } from '../../shared/dialog';
import { BookingEditor } from './booking-editor';
import { Session } from '../../core/auth';

describe('Criar paciente durante uma marcação', () => {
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
    vi.spyOn(Dialog.prototype, 'ngAfterViewInit').mockImplementation(() => {});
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

  function mount(initialPatient?: Patient): void {
    fixture = TestBed.createComponent(BookingEditor);
    fixture.componentRef.setInput('local', '2026-11-10T14:30');
    if (initialPatient) fixture.componentRef.setInput('initialPatient', initialPatient);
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
    fill('durationMinutes', '50');
    fill('expectedPrice', '52.5');
    fill('administrativeNotes', 'Prefere contacto por email.');
  }

  it('regressa com o novo paciente selecionado e conserva o rascunho antes de guardar a marcação', async () => {
    mount();
    const saved = vi.spyOn(fixture.componentInstance.saved, 'emit');
    fillBooking();
    const search = fixture.nativeElement.querySelector('input[type="search"]');
    search.value = patient.name;
    search.dispatchEvent(new Event('input'));
    click('Novo paciente');
    expect(input('name').value).toBe(patient.name);
    fill('phone', patient.phone!);
    click('Criar paciente');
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
    click('Novo paciente');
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
    click('Novo paciente');
    fill('name', 'Novo Paciente Criado Pelo Funcionario');
    fill('phone', '912345678');
    click('Criar paciente');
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
    click('Novo paciente');
    fill('name', patient.name);
    click('Criar paciente');
    created.error(new HttpErrorResponse({ status: 503 }));
    await Promise.resolve();
    fixture.detectChanges();
    expect(input('name').value).toBe(patient.name);
    expect(fixture.nativeElement.querySelector('[role="alert"]').textContent).toContain(
      'temporariamente indisponível',
    );
    expect(api.book).not.toHaveBeenCalled();
    click('Voltar à marcação');
    expect(input('durationMinutes').value).toBe('50');
  });
});
