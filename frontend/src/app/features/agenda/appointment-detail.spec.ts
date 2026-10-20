import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { AppointmentDetails } from '../../core/models';
import { Dialog } from '../../shared/dialog';
import { AppointmentDetail } from './appointment-detail';

describe('Autorização clínica e recebimento integral', () => {
  const appointment = {
    id: 'appointment',
    patientId: 'patient',
    patientName: 'Paciente',
    serviceId: 'service',
    serviceName: 'Consulta',
    practitionerId: 'practitioner',
    practitionerName: 'Ana',
    startsAt: '2030-01-07T10:00:00Z',
    endsAt: '2030-01-07T10:45:00Z',
    expectedPrice: 35,
    status: 'Scheduled' as const,
    version: 1,
    clinicalAccessAuthorized: false,
  };
  const details: AppointmentDetails = {
    appointment,
    xd: { status: 'NotConfigured', customer: null, lastVerifiedAt: null },
  };
  const api = { appointment: vi.fn(), authorizeClinicalAccess: vi.fn() };

  beforeEach(() => {
    vi.clearAllMocks();
    vi.spyOn(Dialog.prototype, 'ngAfterViewInit').mockImplementation(() => {});
    api.appointment.mockReturnValue(of(details));
    api.authorizeClinicalAccess.mockReturnValue(
      of({ ...appointment, version: 2, clinicalAccessAuthorized: true }),
    );
    TestBed.configureTestingModule({
      imports: [AppointmentDetail],
      providers: [provideRouter([]), { provide: ClinicApi, useValue: api }],
    });
    TestBed.inject(Session).user.set({
      id: 'admin',
      name: 'Admin',
      roles: ['Admin'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'UTC',
    });
  });

  async function render() {
    const fixture = TestBed.createComponent(AppointmentDetail);
    fixture.componentRef.setInput('id', 'appointment');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  it('permite autorizar uma marcação existente e atualiza a versão visível', async () => {
    const fixture = await render();
    const button = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((item) => item.textContent?.includes('Autorizar acesso clínico'))!;
    expect(button).toBeTruthy();
    button.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.authorizeClinicalAccess).toHaveBeenCalledWith(appointment);
    expect(fixture.nativeElement.textContent).not.toContain('aguarda autorização');
  });

  it('não disponibiliza autoautorização nem o histórico ao profissional sem autorização', async () => {
    TestBed.inject(Session).user.update((user) => ({
      ...user!,
      roles: ['Practitioner'],
      capabilities: ['Appointments.Manage', 'Agenda.ReadOwn'],
    }));
    const fixture = await render();
    expect(fixture.nativeElement.textContent).toContain('aguarda autorização');
    expect(fixture.nativeElement.textContent).not.toContain('Autorizar acesso clínico');
    expect(fixture.nativeElement.querySelector('gf-own-clinical-records')).toBeNull();
  });

  it('apresenta o valor integral como não editável no formulário de recebimento', async () => {
    const fixture = await render();
    const button = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((item) => item.textContent?.includes('Registar Pagamento'))!;
    button.click();
    fixture.detectChanges();
    const amount = fixture.nativeElement.querySelector(
      'input[formControlName="amount"]',
    ) as HTMLInputElement;
    expect(amount.value).toBe('35');
    expect(amount.readOnly).toBe(true);
  });
});
