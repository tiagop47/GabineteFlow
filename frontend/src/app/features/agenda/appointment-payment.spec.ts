import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { AppointmentDetail } from './appointment-detail';

describe('Recebimento da consulta', () => {
  const showModal = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'showModal');
  const appointment = {
    id: 'appointment',
    patientId: 'patient',
    patientName: 'Ana',
    serviceName: 'Consulta',
    practitionerName: 'Miguel',
    startsAt: '2026-10-15T08:00:00Z',
    endsAt: '2026-10-15T08:45:00Z',
    expectedPrice: 35,
    status: 'Scheduled',
    version: 1,
  };
  const payment = {
    id: 'receipt',
    appointmentId: 'appointment',
    patientId: 'patient',
    type: 'Income',
    amount: 35,
    method: 'Cash',
    description: 'Consulta',
    createdAt: '2026-10-18T19:00:00Z',
    createdBy: 'admin',
  };
  const details = {
    appointment,
    contact: { phone: '912345678', email: 'ana@example.invalid' },
    xd: { status: 'NotLinked', customer: null },
  };
  const api = {
    appointment: vi.fn(),
    addCashMovement: vi.fn(),
    settleFreeAppointment: vi.fn(),
    workspace: () =>
      of({ id: 'clinic', name: 'Principal', timeZone: 'Europe/Lisbon', ticketWidthMm: 80 }),
  };
  beforeEach(() => {
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
      configurable: true,
      value: vi.fn(),
    });
    api.appointment.mockReset().mockReturnValue(of(details));
    api.addCashMovement.mockReset().mockReturnValue(of(payment));
    TestBed.configureTestingModule({
      imports: [AppointmentDetail],
      providers: [provideRouter([]), { provide: ClinicApi, useValue: api }],
    });
    TestBed.inject(Session).user.set({
      id: 'admin',
      name: 'Admin',
      roles: ['Admin'],
      clinicId: 'clinic',
      clinicName: 'Principal',
      timeZone: 'Europe/Lisbon',
      capabilities: ['Agenda.ReadTeam', 'Appointments.Manage', 'Patients.Manage', 'Finance.Read'],
    });
  });
  afterEach(() => {
    vi.restoreAllMocks();
    if (showModal) Object.defineProperty(HTMLDialogElement.prototype, 'showModal', showModal);
    else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
  });
  function mount() {
    const fixture = TestBed.createComponent(AppointmentDetail);
    fixture.componentRef.setInput('id', 'appointment');
    fixture.detectChanges();
    return fixture;
  }
  it('mostra contactos e preserva o recebimento depois de fechar e reimprimir o talão', async () => {
    const fixture = mount();
    const component = fixture.componentInstance;
    expect(fixture.nativeElement.querySelector('a[href="tel:912345678"]')).not.toBeNull();
    expect(
      fixture.nativeElement.querySelector('a[href="mailto:ana@example.invalid"]'),
    ).not.toBeNull();
    component.startPayment();
    await component.submitPayment();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('gf-thermal-ticket')).not.toBeNull();
    component.closePaymentTicket();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('gf-thermal-ticket')).toBeNull();
    expect(fixture.nativeElement.textContent).toContain('Pagamento registado');
    component.startPayment();
    await component.submitPayment();
    component.reprintPayment();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('gf-thermal-ticket')).not.toBeNull();
    expect(api.addCashMovement).toHaveBeenCalledTimes(1);
  });
  it('reconcilia o pagamento de outro operador após conflito e impede nova submissão', async () => {
    const fixture = mount();
    const component = fixture.componentInstance;
    api.addCashMovement.mockReturnValue(
      throwError(
        () => new HttpErrorResponse({ status: 409, error: { title: 'Pagamento já registado' } }),
      ),
    );
    api.appointment.mockReturnValue(of({ ...details, payment }));
    component.startPayment();
    await component.submitPayment();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Reimprimir talão');
    component.startPayment();
    await component.submitPayment();
    expect(api.addCashMovement).toHaveBeenCalledTimes(1);
  });

  it('reapresenta o pagamento com a mesma chave após erro de rede e conclui com sucesso', async () => {
    const fixture = mount();
    const component = fixture.componentInstance;
    api.addCashMovement
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })))
      .mockReturnValueOnce(of(payment));
    component.startPayment();
    await component.submitPayment();
    fixture.detectChanges();
    expect(api.addCashMovement).toHaveBeenCalledTimes(1);
    const [firstBody, firstKey] = api.addCashMovement.mock.calls[0];
    expect(firstKey).toBeTruthy();
    expect(component['paying']()).toBe(true);
    expect(fixture.nativeElement.textContent).toContain(
      'O resultado do pagamento ficou por confirmar. Repita a operação.',
    );
    await component.submitPayment();
    fixture.detectChanges();
    expect(api.addCashMovement).toHaveBeenCalledTimes(2);
    expect(api.addCashMovement.mock.calls[1][0]).toEqual(firstBody);
    expect(api.addCashMovement.mock.calls[1][1]).toBe(firstKey);
    expect(fixture.nativeElement.textContent).toContain('Pagamento registado · 35,00');
    expect(component['paying']()).toBe(false);
  });

  it('gera chave nova após alterar o valor do pagamento', async () => {
    const fixture = mount();
    const component = fixture.componentInstance;
    api.addCashMovement
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })))
      .mockReturnValue(of(payment));
    component.startPayment();
    await component.submitPayment();
    const firstKey = api.addCashMovement.mock.calls[0][1];
    expect(firstKey).toBeTruthy();
    component['paymentForm'].patchValue({ amount: 50 });
    await component.submitPayment();
    fixture.detectChanges();
    expect(api.addCashMovement).toHaveBeenCalledTimes(2);
    const secondCall = api.addCashMovement.mock.calls[1];
    expect(secondCall[0].amount).toBe(50);
    expect(secondCall[1]).toBeTruthy();
    expect(secondCall[1]).not.toBe(firstKey);
  });

  it('trata a repetição de pagamento já registado como sucesso', async () => {
    const fixture = mount();
    const component = fixture.componentInstance;
    api.addCashMovement.mockReturnValue(
      throwError(
        () => new HttpErrorResponse({ status: 409, error: { title: 'Pagamento já registado' } }),
      ),
    );
    api.appointment.mockReturnValue(of({ ...details, payment }));
    component.startPayment();
    await component.submitPayment();
    fixture.detectChanges();
    expect(api.addCashMovement).toHaveBeenCalledTimes(1);
    const key = api.addCashMovement.mock.calls[0][1];
    expect(key).toBeTruthy();
    expect(component['error']()).toBe('');
    expect(component['paying']()).toBe(false);
    expect(fixture.nativeElement.textContent).toContain('Pagamento registado · 35,00');
  });

  it('liquida consulta gratuita (0,00 €) sem criar movimento de caixa e atualiza o estado para liquidada', async () => {
    const freeAppointment = { ...appointment, expectedPrice: 0 };
    api.appointment.mockReturnValue(
      of({ ...details, appointment: freeAppointment, payment: null }),
    );
    api.settleFreeAppointment.mockReturnValue(
      of({ ...freeAppointment, paymentRecorded: true, version: 2 }),
    );
    const fixture = mount();
    const component = fixture.componentInstance;
    fixture.detectChanges();

    const buttons = Array.from(
      fixture.nativeElement.querySelectorAll('button'),
    ) as HTMLButtonElement[];
    const settleBtn = buttons.find(
      (b) => b.textContent?.trim() === 'Liquidar consulta gratuita (0,00 €)',
    );
    expect(settleBtn).toBeDefined();

    component.startPayment();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.settleFreeAppointment).toHaveBeenCalledTimes(1);
    expect(api.addCashMovement).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('Consulta liquidada · 0,00 € (isenta)');
    expect(fixture.nativeElement.textContent).not.toContain('Registar pagamento');
  });

  it.each([35, undefined])(
    'não presume isenção quando falta o recibo de uma consulta paga com preço %s',
    async (expectedPrice) => {
      const paid = { ...appointment, expectedPrice, paymentRecorded: true };
      api.appointment.mockReturnValue(of({ ...details, appointment: paid, payment: null }));
      const fixture = mount();
      expect(fixture.nativeElement.textContent).toContain('Pagamento registado');
      expect(fixture.nativeElement.textContent).not.toContain('isenta');
      expect(fixture.nativeElement.textContent).not.toContain('Registar pagamento');
      expect(fixture.nativeElement.textContent).not.toContain('Reimprimir talão');
      fixture.componentInstance.startPayment();
      expect(api.addCashMovement).not.toHaveBeenCalled();

      api.appointment.mockReturnValue(of({ ...details, appointment: paid, payment }));
      const refresh = Array.from(
        fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
      ).find((button) => button.textContent?.trim() === 'Atualizar dados')!;
      refresh.click();
      fixture.detectChanges();
      await fixture.whenStable();
      fixture.detectChanges();
      expect(fixture.nativeElement.textContent).toContain('Pagamento registado · 35,00');
      expect(fixture.nativeElement.textContent).toContain('Reimprimir talão');
      expect(api.addCashMovement).not.toHaveBeenCalled();
    },
  );

  it('mostra aviso claro quando o pagamento é registado na caixa de amanhã após fecho de hoje', async () => {
    const nextDayNotice =
      'Caixa de hoje já fechada: pagamento registado na caixa de amanhã, 21/11.';
    api.addCashMovement.mockReturnValue(
      of({ ...payment, cashDate: '2026-11-21', notice: nextDayNotice }),
    );
    const fixture = mount();
    const component = fixture.componentInstance;

    component.startPayment();
    await component.submitPayment();
    fixture.detectChanges();

    expect(component['data']()?.appointment.paymentRecorded).toBe(true);
    expect(fixture.nativeElement.textContent).toContain(nextDayNotice);
  });
});
