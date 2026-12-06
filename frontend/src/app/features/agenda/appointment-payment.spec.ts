import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { of, Subject, throwError } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { AppointmentDetail } from './appointment-detail';

describe('Recebimento da marcação', () => {
  const showModal = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'showModal');
  const appointment = {
    id: 'appointment',
    patientId: 'patient',
    patientName: 'Ana',
    serviceName: 'Marcação',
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
    description: 'Marcação',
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
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: ClinicApi, useValue: api },
      ],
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
    const http = TestBed.inject(HttpTestingController);
    for (const request of http.match('/api/appointments/appointment/pre-intake')) {
      request.flush(null, { status: 204, statusText: 'No Content' });
    }
    http.verify();
    vi.restoreAllMocks();
    if (showModal) Object.defineProperty(HTMLDialogElement.prototype, 'showModal', showModal);
    else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
  });
  function mount(packStatus = 200) {
    const fixture = TestBed.createComponent(AppointmentDetail);
    fixture.componentRef.setInput('id', 'appointment');
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    for (const request of http.match('/api/session-packs/patients/patient')) {
      if (packStatus === 200) request.flush([]);
      else request.flush(null, { status: packStatus, statusText: 'Unavailable' });
    }
    fixture.detectChanges();
    return fixture;
  }

  it('CX-102 permite cobrar após aceitar explicitamente a falha na leitura de packs', async () => {
    const fixture = mount(503);
    const component = fixture.componentInstance;
    const root: HTMLElement = fixture.nativeElement;
    component.startPayment();
    expect(component['paying']()).toBe(false);
    const chargeWithoutPack = Array.from(root.querySelectorAll('button')).find(
      (button) => button.textContent?.trim() === 'Cobrar sem usar pack',
    );
    expect(chargeWithoutPack).toBeDefined();
    chargeWithoutPack!.click();
    fixture.detectChanges();
    expect(api.addCashMovement).not.toHaveBeenCalled();
    root.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    await fixture.whenStable();
    expect(api.addCashMovement).toHaveBeenCalledOnce();
  });

  it('CX-102 deixa repetir uma cobrança incerta quando a leitura de packs falhou', async () => {
    const fixture = mount(503);
    const component = fixture.componentInstance;
    const root: HTMLElement = fixture.nativeElement;
    api.addCashMovement.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })));
    Array.from(root.querySelectorAll('button'))
      .find((button) => button.textContent?.trim() === 'Cobrar sem usar pack')!
      .click();
    await component.submitPayment();
    fixture.detectChanges();
    const submit = root.querySelector<HTMLButtonElement>('button[type="submit"]')!;
    expect(submit.textContent).toContain('Repetir com a mesma referência');
    expect(submit.disabled).toBe(false);
    submit.click();
    await fixture.whenStable();
    expect(api.addCashMovement).toHaveBeenCalledTimes(2);
    expect(api.addCashMovement.mock.calls[1]).toEqual(api.addCashMovement.mock.calls[0]);
  });

  it('CX-103 encerra a tentativa incerta quando a releitura mostra a marcação cancelada sem pagamento', async () => {
    const fixture = mount();
    const component = fixture.componentInstance;
    component.startPayment();
    api.addCashMovement.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })));
    api.appointment.mockReturnValue(
      of({ ...details, appointment: { ...appointment, status: 'Cancelled' } }),
    );
    await component.submitPayment();
    fixture.detectChanges();
    expect(component['paying']()).toBe(false);
    expect(component['hasUncertainPayment']()).toBe(false);
    expect(fixture.nativeElement.textContent).toContain(
      'A marcação foi cancelada. Não existe um pagamento registado.',
    );
    expect(fixture.nativeElement.textContent).not.toContain('Repetir com a mesma referência');
    expect(api.addCashMovement).toHaveBeenCalledOnce();
  });
  it('mostra a recusa da repetição e conserva a referência da tentativa original', async () => {
    const { componentInstance: component } = mount();
    api.addCashMovement
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })))
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 403 })));
    component.startPayment();
    await component.submitPayment();
    await component.submitPayment();
    expect(component['error']()).toContain('Não tem permissão para esta ação');
    expect(component['hasUncertainPayment']()).toBe(true);
    expect(api.addCashMovement.mock.calls[1]).toEqual(api.addCashMovement.mock.calls[0]);
  });

  it('só oferece o pagamento de um pedido online depois de aceite, salvo para retomar uma tentativa', () => {
    const labels = (root: HTMLElement) =>
      Array.from(root.querySelectorAll('button')).map((button) => button.textContent!.trim());
    expect(labels(mount().nativeElement)).toContain('Registar pagamento');

    api.appointment.mockReturnValue(
      of({ ...details, appointment: { ...appointment, pendingApproval: true } }),
    );
    const fixture = mount();
    expect(labels(fixture.nativeElement)).not.toContain('Registar pagamento');
  });

  it('protege o rascunho ao abrir a ficha e só permite descartar quando a operação termina', () => {
    const fixture = mount();
    const component = fixture.componentInstance;
    const root: HTMLElement = fixture.nativeElement;
    const router = TestBed.inject(Router);
    const navigate = vi.spyOn(router, 'navigate').mockResolvedValue(true);
    vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
    const closed = vi.fn();
    component.closed.subscribe(closed);
    component.startPayment();
    fixture.detectChanges();
    const notes = root.querySelector<HTMLInputElement>('input[formcontrolname="notes"]')!;
    notes.value = 'Nota fictícia';
    notes.dispatchEvent(new Event('input'));
    root.querySelector<HTMLAnchorElement>('a[href="/pacientes/patient"]')!.click();
    fixture.detectChanges();
    expect(closed).not.toHaveBeenCalled();
    expect(navigate).not.toHaveBeenCalled();
    const browserNavigation = vi.mocked(router.navigateByUrl);
    expect(browserNavigation).not.toHaveBeenCalled();
    expect(root.textContent).toContain('Descartar alterações?');
    const discard = Array.from(root.querySelectorAll('button')).find(
      (button) => button.textContent?.trim() === 'Descartar e fechar',
    )!;
    component['busy'].set(true);
    fixture.detectChanges();
    expect(discard.disabled).toBe(true);
    discard.click();
    expect(closed).not.toHaveBeenCalled();
    expect(notes.value).toBe('Nota fictícia');
    component['busy'].set(false);
    fixture.detectChanges();
    discard.click();
    expect(closed).toHaveBeenCalledOnce();
    expect(navigate).toHaveBeenCalledWith(['/pacientes', 'patient']);
  });

  it('impede descartar um rascunho enquanto uma operação está ocupada', () => {
    const fixture = mount();
    const component = fixture.componentInstance;
    const closed = vi.fn();
    component.closed.subscribe(closed);
    component['confirmDiscard'].set(true);
    component['busy'].set(true);
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    const buttons = Array.from(
      root.querySelectorAll<HTMLButtonElement>('gf-dialog:last-of-type button'),
    ).filter((button) =>
      ['Continuar a editar', 'Descartar e fechar'].includes(button.textContent!.trim()),
    );
    expect(buttons).toHaveLength(2);
    expect(buttons.every((button) => button.disabled)).toBe(true);
    component['discardAndClose']();
    expect(closed).not.toHaveBeenCalled();
  });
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

  it('não marca como paga outra marcação aberta enquanto o pagamento anterior terminava', async () => {
    const fixture = mount();
    const component = fixture.componentInstance;
    const pending = new Subject<typeof payment>();
    api.addCashMovement.mockReturnValueOnce(pending);
    const other = { ...details, appointment: { ...appointment, id: 'other', patientName: 'Rui' } };
    api.appointment.mockReturnValue(of(other));
    const changed = vi.fn();
    component.changed.subscribe(changed);
    component.startPayment();
    const submitted = component.submitPayment();
    const http = TestBed.inject(HttpTestingController);
    const flushOpen = () => {
      for (const request of http.match(() => true)) {
        if (request.request.url.includes('/pre-intake'))
          request.flush(null, { status: 204, statusText: 'No Content' });
        else request.flush([]);
      }
    };
    flushOpen();
    fixture.componentRef.setInput('id', 'other');
    fixture.detectChanges();
    flushOpen();
    pending.next(payment);
    pending.complete();
    await submitted;
    fixture.detectChanges();
    expect(component['data']()?.appointment.id).toBe('other');
    expect(component['data']()?.appointment.paymentRecorded).toBeFalsy();
    expect(component['data']()?.payment).toBeFalsy();
    expect(changed).toHaveBeenCalled();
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
      'O resultado do pagamento ficou por confirmar.',
    );
    await component.submitPayment();
    fixture.detectChanges();
    expect(api.addCashMovement).toHaveBeenCalledTimes(2);
    expect(api.addCashMovement.mock.calls[1][0]).toEqual(firstBody);
    expect(api.addCashMovement.mock.calls[1][1]).toBe(firstKey);
    expect(fixture.nativeElement.textContent).toContain('Pagamento registado · 35,00');
    expect(component['paying']()).toBe(false);
  });

  it('preserva a chave e o corpo originais, mesmo se o formulário mudar após uma falha de rede', async () => {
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
    expect(secondCall[0].amount).toBe(35);
    expect(secondCall[1]).toBe(firstKey);
  });

  it.each(['toque no fundo', 'Escape'])(
    'pede confirmação ao fechar com %s depois de Voltar de um pagamento incerto',
    async (gesture) => {
      const fixture = mount();
      const element: HTMLElement = fixture.nativeElement;
      const component = fixture.componentInstance;
      const close = vi.fn();
      component.closed.subscribe(close);
      api.addCashMovement.mockReturnValueOnce(
        throwError(() => new HttpErrorResponse({ status: 0 })),
      );
      component.startPayment();
      await component.submitPayment();
      fixture.detectChanges();
      const button = (text: string) =>
        Array.from(element.querySelectorAll('button')).find((b) => b.textContent?.trim() === text)!;
      button('Voltar').click();
      fixture.detectChanges();
      const dialog = element.querySelector('dialog')!;
      if (gesture === 'Escape') {
        dialog.dispatchEvent(new Event('cancel', { cancelable: true }));
      } else {
        for (const event of ['pointerdown', 'pointerup', 'click']) {
          dialog.dispatchEvent(new MouseEvent(event, { bubbles: true, clientX: -1 }));
        }
      }
      fixture.detectChanges();
      expect(close).not.toHaveBeenCalled();
      expect(element.textContent).toContain('Descartar alterações?');
      expect(element.textContent).toContain('proteção contra duplicação');
      button('Continuar a editar').click();
      component.startPayment();
      await component.submitPayment();
      expect(api.addCashMovement.mock.calls[1]).toEqual(api.addCashMovement.mock.calls[0]);
    },
  );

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

  it('liquida marcação gratuita (0,00 €) sem criar movimento de caixa e atualiza o estado para liquidada', async () => {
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
      (b) => b.textContent?.trim() === 'Liquidar marcação gratuita (0,00 €)',
    );
    expect(settleBtn).toBeDefined();

    component.startPayment();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.settleFreeAppointment).toHaveBeenCalledTimes(1);
    expect(api.addCashMovement).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('Marcação liquidada · 0,00 € (isenta)');
    expect(fixture.nativeElement.textContent).not.toContain('Registar pagamento');
  });

  it.each([35, undefined])(
    'não presume isenção quando falta o recibo de uma marcação paga com preço %s',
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
