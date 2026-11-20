import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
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
  const api = { appointment: vi.fn(), authorizeClinicalAccess: vi.fn(), transition: vi.fn() };

  afterEach(() => {
    vi.restoreAllMocks();
    vi.useRealTimers();
  });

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

  it('mostra esqueletos e um estado acessível enquanto carrega a marcação', async () => {
    api.appointment.mockReturnValue(new Subject<AppointmentDetails>());
    const fixture = await render();
    const status = fixture.nativeElement.querySelector('p[role="status"]') as HTMLElement;
    expect(status.textContent).toContain('A carregar a marcação');
    expect(status.classList).toContain('sr-only');
    expect(fixture.nativeElement.querySelector('[data-detail-skeleton]')).not.toBeNull();
  });

  it('tem uma só ação principal quando a consulta já começou', async () => {
    vi.spyOn(Date, 'now').mockReturnValue(Date.parse('2030-01-07T10:15:00Z'));
    const fixture = await render();
    const primaries = Array.from(
      fixture.nativeElement.querySelectorAll(
        '.action-grid button[gfButton]',
      ) as NodeListOf<HTMLElement>,
    ).filter((button) => button.classList.contains('bg-brand-700'));
    expect(primaries.map((button) => button.textContent?.trim())).toEqual([
      'Terminar agora e libertar agenda',
    ]);
    const confirm = Array.from(
      fixture.nativeElement.querySelectorAll(
        '.action-grid button[gfButton]',
      ) as NodeListOf<HTMLElement>,
    ).find((button) => button.textContent?.includes('Confirmar presença'))!;
    expect(confirm.classList).toContain('bg-surface');
    expect(confirm.classList).not.toContain('bg-brand-700');
  });

  it('usa minúsculas no recebimento e campos com o tamanho do produto', async () => {
    const fixture = await render();
    Array.from(fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>)
      .find((item) => item.textContent?.includes('Registar pagamento'))!
      .click();
    fixture.detectChanges();
    const text = fixture.nativeElement.textContent as string;
    expect(text).toContain('Método de pagamento');
    expect(text).toContain('Confirmar e emitir talão');
    expect(text).not.toContain('&');
    expect(text).not.toContain('Notas / Observações');
    for (const name of ['amount', 'method', 'notes']) {
      expect(
        fixture.nativeElement.querySelector(`[formcontrolname="${name}"]`).classList,
      ).toContain('text-base');
    }
  });

  it('apresenta o valor integral como não editável no formulário de recebimento', async () => {
    const fixture = await render();
    const button = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((item) => item.textContent?.includes('Registar pagamento'))!;
    button.click();
    fixture.detectChanges();
    const amount = fixture.nativeElement.querySelector(
      'input[formControlName="amount"]',
    ) as HTMLInputElement;
    expect(amount.value).toBe('35');
    expect(amount.readOnly).toBe(true);
  });

  it('confirma a libertação do tempo restante e atualiza a consulta sem alterar o pagamento', async () => {
    const now = Date.parse('2030-01-07T10:15:00Z');
    vi.spyOn(Date, 'now').mockReturnValue(now);
    const paid = { ...appointment, status: 'Confirmed' as const, paymentRecorded: true };
    api.appointment.mockReturnValue(of({ ...details, appointment: paid }));
    api.transition.mockReturnValue(
      of({ ...paid, endsAt: new Date(now).toISOString(), status: 'Completed', version: 2 }),
    );
    const fixture = await render();
    const changed = vi.fn();
    fixture.componentInstance.changed.subscribe(changed);
    const finish = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((button) => button.textContent?.includes('Terminar agora e libertar agenda'))!;
    expect(finish).toBeTruthy();
    finish.click();
    fixture.detectChanges();
    expect(api.transition).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('o tempo restante ficará livre');
    expect(fixture.nativeElement.textContent).toContain('pagamento mantêm-se');
    const confirm = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((button) => button.textContent?.includes('Sim, continuar'))!;
    confirm.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.transition).toHaveBeenCalledExactlyOnceWith(paid, 'complete');
    expect(changed).toHaveBeenCalledOnce();
    expect(fixture.nativeElement.textContent).toContain('10:15');
    expect(fixture.nativeElement.textContent).toContain('Concluída');
    expect(fixture.nativeElement.textContent).not.toContain('Terminar agora e libertar agenda');
  });

  it('disponibiliza a conclusão quando chega a hora de início sem reabrir o diálogo', () => {
    vi.useFakeTimers();
    const clock = vi.spyOn(Date, 'now').mockReturnValue(Date.parse('2030-01-07T09:59:00Z'));
    const active = TestBed.createComponent(AppointmentDetail);
    active.componentRef.setInput('id', 'appointment');
    active.detectChanges();
    expect(active.nativeElement.textContent).not.toContain('Terminar agora e libertar agenda');
    expect(active.nativeElement.textContent).toContain('depois da hora de início');
    clock.mockReturnValue(Date.parse('2030-01-07T10:01:00Z'));
    vi.advanceTimersByTime(15000);
    active.detectChanges();
    expect(active.nativeElement.textContent).toContain('Terminar agora e libertar agenda');
    active.destroy();
  });

  it('mantém o horário e permite atualizar os dados se a conclusão falhar', async () => {
    vi.spyOn(Date, 'now').mockReturnValue(Date.parse('2030-01-07T10:15:00Z'));
    api.transition.mockReturnValue(throwError(() => ({ status: 412 })));
    const fixture = await render();
    const changed = vi.fn();
    fixture.componentInstance.changed.subscribe(changed);
    await fixture.componentInstance.action('complete');
    fixture.detectChanges();
    expect(changed).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('10:45');
    expect(fixture.nativeElement.textContent).toContain('Atualizar dados da marcação');
  });

  it('recarrega a versão mais recente ao clicar Atualizar dados da marcação após 412', async () => {
    const updatedAppointment = { ...appointment, version: 3 };
    api.transition
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 412 })))
      .mockReturnValueOnce(of({ ...updatedAppointment, status: 'Confirmed', version: 4 }));
    api.appointment
      .mockReturnValueOnce(of(details))
      .mockReturnValueOnce(of({ ...details, appointment: updatedAppointment }));

    const fixture = await render();
    await fixture.componentInstance.action('confirm');
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Atualizar dados da marcação');

    const reloadBtn = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((b) => b.textContent?.includes('Atualizar dados da marcação'))!;
    reloadBtn.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    await fixture.componentInstance.action('confirm');
    expect(api.transition).toHaveBeenLastCalledWith(updatedAppointment, 'confirm');
  });
});
