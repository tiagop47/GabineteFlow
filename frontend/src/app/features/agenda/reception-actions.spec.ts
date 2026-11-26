import { TestBed } from '@angular/core/testing';
import { Subject, of, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { Appointment } from '../../core/models';
import { ReceptionActions } from './reception-actions';

describe('Receção de cliente de um colega', () => {
  const api = { arrival: vi.fn() };
  const session = {
    can: vi.fn(),
    timeZone: vi.fn(() => 'Europe/Lisbon'),
    user: vi.fn(() => ({ clinicName: 'Gabinete' })),
  };
  const appointment: Appointment = {
    id: 'booking',
    patientId: 'patient',
    patientName: 'Maria',
    patientPhone: '+351912345678',
    serviceId: 'service',
    serviceName: 'Marcação',
    practitionerId: 'colleague',
    practitionerName: 'Ana',
    startsAt: '2030-01-07T10:00:00Z',
    endsAt: '2030-01-07T11:00:00Z',
    status: 'Confirmed',
    attendance: 'Expected',
    version: 1,
  };
  beforeEach(() => {
    vi.resetAllMocks();
    session.can.mockReturnValue(true);
    TestBed.configureTestingModule({
      providers: [
        { provide: ClinicApi, useValue: api },
        { provide: Session, useValue: session },
      ],
    });
  });
  function create(value = appointment) {
    const fixture = TestBed.createComponent(ReceptionActions);
    fixture.componentRef.setInput('appointment', value);
    fixture.detectChanges();
    return fixture;
  }
  it('evita duplo clique enquanto guarda e conserva o contacto ao receber a resposta mínima', async () => {
    const pending = new Subject<Appointment>();
    api.arrival.mockReturnValue(pending);
    const fixture = create();
    const changed = vi.fn();
    fixture.componentInstance.changed.subscribe(changed);
    const first = fixture.componentInstance['arrive']();
    await fixture.componentInstance['arrive']();
    expect(api.arrival).toHaveBeenCalledOnce();
    pending.next({ ...appointment, patientPhone: undefined, attendance: 'Arrived', version: 2 });
    await first;
    expect(changed).toHaveBeenCalledWith(
      expect.objectContaining({
        attendance: 'Arrived',
        version: 2,
        patientPhone: appointment.patientPhone,
      }),
    );
  });
  it('recusa transições sem permissão, pendentes ou de marcações já recebidas', async () => {
    api.arrival.mockReturnValue(of(appointment));
    session.can.mockReturnValue(false);
    const fixture = create();
    await fixture.componentInstance['arrive']();
    session.can.mockReturnValue(true);
    for (const value of [
      { ...appointment, pendingApproval: true },
      { ...appointment, attendance: 'Arrived' as const },
      { ...appointment, status: 'Completed' as const },
    ]) {
      fixture.componentRef.setInput('appointment', value);
      await fixture.componentInstance['arrive']();
    }
    expect(api.arrival).not.toHaveBeenCalled();
  });
  it('apresenta falha sem repetir automaticamente o pedido', async () => {
    api.arrival.mockReturnValue(throwError(() => new Error('Falha')));
    const fixture = create();
    await fixture.componentInstance['arrive']();
    fixture.detectChanges();
    expect(api.arrival).toHaveBeenCalledOnce();
    expect(fixture.nativeElement.querySelector('gf-alert')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('button').disabled).toBe(false);
  });

  const whatsappLink = (root: HTMLElement) =>
    Array.from(root.querySelectorAll('a')).find((a) => a.getAttribute('href')?.includes('wa.me'));

  it('mostra link WhatsApp em marcação futura agendada ou confirmada', () => {
    for (const status of ['Scheduled', 'Confirmed'] as const) {
      const fixture = create({
        ...appointment,
        status,
        serviceName: 'Serviço Sigiloso',
        administrativeNotes: 'NOTA-CLINICA-SECRETA',
      });
      fixture.detectChanges();
      const link = whatsappLink(fixture.nativeElement);
      expect(link).toBeDefined();
      expect(link!.getAttribute('target')).toBe('_blank');
      expect(link!.getAttribute('rel')).toBe('noopener noreferrer');
      const href = link!.getAttribute('href')!;
      expect(href).toContain('https://wa.me/351912345678?text=');
      const message = decodeURIComponent(href.split('text=')[1]);
      expect(message).toContain('confirmamos a sua marcação');
      expect(message).not.toContain('Serviço Sigiloso');
      expect(message).not.toContain('NOTA-CLINICA-SECRETA');
    }
  });

  it('oculta o link WhatsApp em estados terminais, pendentes, presentes ou passados', () => {
    const cases: Appointment[] = [
      { ...appointment, status: 'Cancelled' },
      { ...appointment, status: 'Completed' },
      { ...appointment, status: 'NoShow' },
      { ...appointment, pendingApproval: true },
      { ...appointment, attendance: 'Arrived' },
      { ...appointment, attendance: 'InService' },
      { ...appointment, startsAt: '2020-01-07T10:00:00Z', endsAt: '2020-01-07T11:00:00Z' },
      { ...appointment, patientPhone: null },
      { ...appointment, patientPhone: undefined },
    ];
    for (const value of cases) {
      const fixture = create(value);
      fixture.detectChanges();
      expect(whatsappLink(fixture.nativeElement)).toBeUndefined();
    }
  });
});
