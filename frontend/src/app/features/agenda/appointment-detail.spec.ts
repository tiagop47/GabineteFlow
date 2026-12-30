import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { firstValueFrom, of, Subject, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { Appointment, AppointmentDetails, Practitioner } from '../../core/models';
import { ToastService } from '../../shared/ui/toast';
import { AppointmentDetail } from './appointment-detail';

describe('Autorização clínica e recebimento integral', () => {
  const appointment = {
    id: 'appointment',
    patientId: 'patient',
    patientName: 'Cliente',
    serviceId: 'service',
    serviceName: 'Marcação',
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
  const api = {
    appointment: vi.fn(),
    addCashMovement: vi.fn(),
    authorizeClinicalAccess: vi.fn(),
    attendance: vi.fn(),
    transition: vi.fn(),
    reschedule: vi.fn(),
    settleFreeAppointment: vi.fn(),
    practitioners: vi.fn(),
    workspace: () => of({ id: 'clinic', name: 'Gabinete', timeZone: 'UTC', ticketWidthMm: 80 }),
  };
  let http: HttpTestingController;

  afterEach(() => {
    http?.verify();
    vi.restoreAllMocks();
    vi.useRealTimers();
  });

  beforeEach(() => {
    vi.clearAllMocks();
    api.appointment.mockReturnValue(of(details));
    api.practitioners.mockReturnValue(
      of([
        { id: 'practitioner', name: 'Ana', active: true },
        { id: 'practitioner-2', name: 'Bruno', active: true },
      ]),
    );
    api.authorizeClinicalAccess.mockReturnValue(
      of({ ...appointment, version: 2, clinicalAccessAuthorized: true }),
    );
    TestBed.configureTestingModule({
      imports: [AppointmentDetail],
      providers: [
        provideRouter([]),
        { provide: ClinicApi, useValue: api },
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(Session).user.set({
      id: 'admin',
      name: 'Admin',
      roles: ['Admin'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'UTC',
    });
  });

  function flushPreIntake(status = 204) {
    for (const req of http.match((r) => r.url.includes('/pre-intake'))) {
      req.flush(null, { status, statusText: status === 204 ? 'No Content' : 'Error' });
    }
  }

  function flushSessionPacks(packs: unknown[] = []) {
    for (const req of http.match((r) => r.url.includes('/session-packs/patients/'))) {
      req.flush(packs);
    }
  }

  async function render(options?: {
    flushPreIntake?: boolean;
    flushPacks?: boolean;
    packs?: unknown[];
  }) {
    const fixture = TestBed.createComponent(AppointmentDetail);
    fixture.componentRef.setInput('id', 'appointment');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    if (options?.flushPacks !== false) {
      flushSessionPacks(options?.packs ?? []);
      await fixture.whenStable();
      fixture.detectChanges();
    }
    if (options?.flushPreIntake !== false) {
      flushPreIntake();
      await fixture.whenStable();
      fixture.detectChanges();
    }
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

  function openMore(fixture: { nativeElement: HTMLElement; detectChanges(): void }) {
    fixture.nativeElement
      .querySelector<HTMLButtonElement>('[aria-controls="appointment-more-actions"]')!
      .click();
    fixture.detectChanges();
  }

  it('anula chegada com a versão lida e deixa de oferecer a reversão após iniciar atendimento', async () => {
    const arrived: Appointment = { ...appointment, attendance: 'Arrived', version: 7 };
    api.appointment.mockReturnValue(of({ ...details, appointment: arrived }));
    api.attendance.mockReturnValue(of({ ...arrived, attendance: 'Expected', version: 8 }));
    const fixture = await render();
    const html = fixture.nativeElement as HTMLElement;
    expect(html.querySelectorAll('.action-grid button').length).toBeLessThanOrEqual(3);
    expect(html.textContent).not.toContain('Cancelar marcação');
    openMore(fixture);
    await fixture.whenStable();
    fixture.detectChanges();
    expect((document.activeElement as HTMLElement).textContent).toContain('Anular chegada');
    Array.from(html.querySelectorAll<HTMLButtonElement>('button'))
      .find((b) => b.textContent?.trim() === 'Anular chegada')!
      .click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.attendance).toHaveBeenCalledExactlyOnceWith(arrived, 'Expected');
    expect(html.textContent).toContain('Registar chegada');
    api.appointment.mockReturnValue(
      of({ ...details, appointment: { ...arrived, attendance: 'InService' } }),
    );
    fixture.componentInstance.reload();
    fixture.detectChanges();
    await fixture.whenStable();
    flushSessionPacks();
    flushPreIntake();
    fixture.detectChanges();
    openMore(fixture);
    expect(html.textContent).not.toContain('Anular chegada');
  });

  it('tem uma só ação principal quando a marcação já começou', async () => {
    vi.spyOn(Date, 'now').mockReturnValue(Date.parse('2030-01-07T10:15:00Z'));
    api.appointment.mockReturnValue(
      of({ ...details, appointment: { ...appointment, attendance: 'InService' } }),
    );
    const fixture = await render();
    const primaries = Array.from(
      fixture.nativeElement.querySelectorAll(
        '.action-grid button[gfButton]',
      ) as NodeListOf<HTMLElement>,
    ).filter((button) => button.classList.contains('bg-brand-700'));
    expect(primaries.map((button) => button.textContent?.trim())).toEqual([
      'Terminar agora e libertar agenda',
    ]);
    openMore(fixture);
    const confirm = Array.from(
      fixture.nativeElement.querySelectorAll(
        '[data-appointment-more] button[gfButton]',
      ) as NodeListOf<HTMLElement>,
    ).find((button) => button.textContent?.includes('Confirmar presença'))!;
    expect(confirm.classList).toContain('bg-transparent');
    expect(confirm.classList).not.toContain('bg-brand-700');
  });

  it('desativa as ações durante o registo e anuncia a chegada com foco no título', async () => {
    vi.spyOn(Date, 'now').mockReturnValue(Date.parse('2030-01-07T10:15:00Z'));
    const pending = new Subject<Appointment>();
    api.attendance.mockReturnValue(pending);
    const fixture = await render();
    const html = fixture.nativeElement as HTMLElement;
    openMore(fixture);
    const actions = Array.from(
      html.querySelectorAll<HTMLButtonElement>(
        '.action-grid button, [data-appointment-more] button',
      ),
    );
    const blocked = ['Registar pagamento'].map((label) =>
      actions.find((button) => button.textContent?.trim() === label)!,
    );
    actions.find((button) => button.textContent?.includes('Registar chegada'))!.click();
    fixture.detectChanges();
    for (const button of blocked) {
      expect(button.disabled).toBe(true);
      expect(button.textContent).toContain('A guardar…');
    }
    openMore(fixture);
    const menuActions = Array.from(
      html.querySelectorAll<HTMLButtonElement>('#appointment-more-actions button'),
    );
    expect(menuActions).toHaveLength(4);
    expect(menuActions.every((button) => button.disabled)).toBe(true);
    pending.next({ ...appointment, attendance: 'Arrived' });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(html.querySelector('.detail-title > div > gf-badge')?.textContent).toContain(
      'Na receção · Chegou',
    );
    expect(html.querySelector('[role="status"].sr-only')?.textContent).toContain(
      'Chegada registada.',
    );
    expect(document.activeElement).toBe(html.querySelector('.detail-title h3'));
    expect(blocked.every((button) => !button.disabled)).toBe(true);
    expect(
      Array.from(
        html.querySelectorAll<HTMLButtonElement>('#appointment-more-actions button'),
      ).every((button) => !button.disabled),
    ).toBe(true);
  });

  it.each(['Registar falta', 'Cancelar marcação'])(
    'dá foco à ação segura e distingue a confirmação de %s',
    async (label) => {
      vi.spyOn(Date, 'now').mockReturnValue(Date.parse('2030-01-07T10:15:00Z'));
      const fixture = await render();
      const html = fixture.nativeElement as HTMLElement;
      openMore(fixture);
      Array.from(html.querySelectorAll<HTMLButtonElement>('[data-appointment-more] button'))
        .find((button) => button.textContent?.includes(label))!
        .click();
      fixture.detectChanges();
      const [back, confirm] = Array.from(
        html.querySelectorAll<HTMLButtonElement>('.confirmation button'),
      );
      expect(back.textContent).toContain('Voltar');
      expect(document.activeElement).toBe(back);
      expect(confirm.classList).toContain('bg-danger-soft');
      if (label === 'Cancelar marcação') {
        expect(confirm.textContent).toContain('Confirmar cancelamento');
        expect(html.querySelector('.confirmation')?.textContent).toContain('Cliente');
        expect(html.querySelector('.confirmation')?.textContent).toContain('10:00');
        expect(html.querySelector('.confirmation')?.textContent).toContain(
          'não pode ser revertido',
        );
      }
      back.click();
      fixture.detectChanges();
      expect(api.transition).not.toHaveBeenCalled();
    },
  );

  it('mostra e foca o erro de ação antes da informação da marcação', async () => {
    const pending = new Subject<Appointment>();
    api.transition.mockReturnValue(pending);
    const fixture = await render();
    const html = fixture.nativeElement as HTMLElement;
    const save = fixture.componentInstance.action('confirm');
    pending.error(new HttpErrorResponse({ status: 503 }));
    await save;
    fixture.detectChanges();
    const alert = html.querySelector('gf-alert[tone="danger"]')!;
    expect(alert).not.toBeNull();
    expect(html.querySelector('.detail-title')!.compareDocumentPosition(alert)).toBe(
      Node.DOCUMENT_POSITION_PRECEDING,
    );
    expect(alert.contains(document.activeElement)).toBe(true);
    expect(alert.textContent).toContain('Atualizar dados da marcação');
  });

  it('define uma coluna e permite quebrar texto nos detalhes e nas ações até 720 px', async () => {
    const fixture = await render();
    const html = fixture.nativeElement as HTMLElement;
    const rules = Array.from(document.styleSheets)
      .flatMap((sheet) => Array.from(sheet.cssRules))
      .filter(
        (rule): rule is CSSMediaRule =>
          rule instanceof CSSMediaRule && rule.conditionText === '(max-width: 720px)',
      )
      .flatMap((rule) => Array.from(rule.cssRules))
      .filter((rule): rule is CSSStyleRule => rule instanceof CSSStyleRule);
    const stylesFor = (selector: string) => {
      const target = html.querySelector(selector)!;
      return rules.find((rule) => target.matches(rule.selectorText))?.style;
    };
    for (const selector of ['.details-grid', '.action-grid']) {
      expect(stylesFor(selector)?.getPropertyValue('grid-template-columns')).toBe('1fr');
    }
    for (const selector of ['.details-grid dd', '.action-grid button', '.detail-title > div']) {
      expect(stylesFor(selector)?.getPropertyValue('min-width')).toMatch(/^0(?:px)?$/);
      expect(stylesFor(selector)?.getPropertyValue('overflow-wrap')).toBe('anywhere');
    }
    expect(html.querySelector('.action-grid button')?.classList).toContain('min-h-11');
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

  it('CX-102 distingue carga, falha transitória, ausência de packs e acesso recusado', async () => {
    const fixture = await render({ flushPacks: false });
    const root = fixture.nativeElement as HTMLElement;
    const packRead = () => http.expectOne('/api/session-packs/patients/patient');
    const initialRequest = packRead();
    const retry = () =>
      Array.from(root.querySelectorAll('button'))
        .find((button) => button.textContent?.includes('Voltar a verificar packs'))!
        .click();
    expect(root.textContent).toContain('A verificar packs');
    initialRequest.flush(null, { status: 503, statusText: 'Unavailable' });
    fixture.detectChanges();
    expect(root.textContent).toContain('Não foi possível verificar os packs');
    retry();
    fixture.detectChanges();
    packRead().flush([]);
    fixture.detectChanges();
    expect(root.textContent).toContain('Sem packs elegíveis');
    fixture.componentInstance.reload();
    fixture.detectChanges();
    packRead().flush(null, { status: 403, statusText: 'Forbidden' });
    flushPreIntake();
    fixture.detectChanges();
    expect(root.textContent).toContain('Sem acesso aos packs');
  });

  it('CX-103 termina a tentativa recusada com 409 e apresenta a marcação atualizada', async () => {
    api.addCashMovement.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    const fixture = await render();
    api.appointment.mockReturnValue(
      of({
        ...details,
        appointment: { ...appointment, status: 'Cancelled' },
      }),
    );
    fixture.componentInstance.startPayment();
    await fixture.componentInstance.submitPayment();
    fixture.detectChanges();
    expect(api.appointment).toHaveBeenCalledTimes(2);
    expect(fixture.nativeElement.textContent).toContain('Cancelada');
    expect(fixture.nativeElement.textContent).not.toContain('Repetir com a mesma referência');
    expect(fixture.componentInstance['hasUncertainPayment']()).toBe(false);
  });

  it('CX-103 conserva os dados e a referência quando o 409 não resolve a primeira tentativa', async () => {
    api.addCashMovement
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })))
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 409 })));
    const fixture = await render();
    fixture.componentInstance.startPayment();
    await fixture.componentInstance.submitPayment();
    await fixture.componentInstance.submitPayment();
    expect(api.addCashMovement.mock.calls[1]).toEqual(api.addCashMovement.mock.calls[0]);
    expect(fixture.componentInstance['hasUncertainPayment']()).toBe(true);
    expect(fixture.componentInstance['paying']()).toBe(true);
  });

  it('pede confirmação antes de sair de um pagamento por confirmar e conserva a referência', async () => {
    api.addCashMovement.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 0 })));
    const fixture = await render();
    const page = fixture.componentInstance;
    page.startPayment();
    await page.submitPayment();
    expect(page.hasUnsavedChanges()).toBe(true);

    const keep = firstValueFrom(page.requestLeaveConfirmation());
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const discardDialog = Array.from(root.querySelectorAll('gf-dialog')).at(-1)!;
    expect(discardDialog.textContent).toContain('O pagamento pode ter ficado registado');
    Array.from(discardDialog.querySelectorAll('button'))
      .find((button) => button.textContent?.trim() === 'Continuar a editar')!
      .click();
    expect(await keep).toBe(false);
    await page.submitPayment();
    expect(api.addCashMovement.mock.calls[1]).toEqual(api.addCashMovement.mock.calls[0]);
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

  it('cancela com a versão atualizada depois de registar o pagamento e fechar o talão', async () => {
    const payment = {
      id: 'receipt',
      appointmentId: appointment.id,
      patientId: appointment.patientId,
      type: 'Income',
      amount: 35,
      method: 'Cash',
      description: 'Recebimento da consulta',
      createdAt: '2029-12-01T10:00:00Z',
      createdBy: 'admin',
    };
    const paid = { ...appointment, paymentRecorded: true, version: 2 };
    api.addCashMovement.mockReturnValue(of(payment));
    api.transition.mockReturnValue(of({ ...paid, status: 'Cancelled', version: 3 }));
    const fixture = await render();
    const root = fixture.nativeElement as HTMLElement;
    const clickButton = (label: string, container = root) => {
      const button = Array.from(container.querySelectorAll('button')).find(
        (item) => item.textContent?.trim() === label,
      )!;
      button.click();
      fixture.detectChanges();
    };
    api.appointment.mockReturnValue(of({ ...details, appointment: paid, payment }));

    clickButton('Registar pagamento');
    clickButton('Confirmar e emitir talão');
    await fixture.whenStable();
    fixture.detectChanges();
    clickButton('Fechar', root.querySelector<HTMLElement>('gf-thermal-ticket')!);

    openMore(fixture);
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(
        Array.from(root.querySelectorAll('button')).some(
          (item) => item.textContent?.trim() === 'Cancelar marcação',
        ),
      ).toBe(true);
    });
    clickButton('Cancelar marcação');
    clickButton('Confirmar cancelamento');
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.transition).toHaveBeenCalledWith(paid, 'cancel');
    expect(root.querySelector('[role="status"].sr-only')?.textContent).toContain(
      'Marcação cancelada.',
    );
    expect(document.activeElement).toBe(root.querySelector('.detail-title h3'));
  });

  it('conserva o horário proposto quando desiste de sair dos detalhes', async () => {
    const fixture = await render();
    const root = fixture.nativeElement as HTMLElement;
    Array.from(root.querySelectorAll<HTMLButtonElement>('.action-grid button'))
      .find((button) => button.textContent?.trim() === 'Reagendar')!
      .click();
    fixture.detectChanges();
    const start = root.querySelector<HTMLInputElement>('input[type="datetime-local"]')!;
    start.value = '2030-01-08T14:00';
    start.dispatchEvent(new Event('input'));
    expect(fixture.componentInstance.hasUnsavedChanges()).toBe(true);

    const keep = firstValueFrom(fixture.componentInstance.requestLeaveConfirmation());
    fixture.detectChanges();
    expect(root.textContent).toContain('Descartar alterações?');
    Array.from(root.querySelectorAll('button'))
      .find((button) => button.textContent?.trim() === 'Continuar a editar')!
      .click();
    expect(await keep).toBe(false);
    expect(start.value).toBe('2030-01-08T14:00');
    expect(api.reschedule).not.toHaveBeenCalled();

    // Unsubscribing (cancelled navigation) closes the discard prompt cleanly.
    const sub = fixture.componentInstance.requestLeaveConfirmation().subscribe();
    fixture.detectChanges();
    expect(root.textContent).toContain('Descartar alterações?');
    sub.unsubscribe();
    fixture.detectChanges();
    expect(root.textContent).not.toContain('Descartar alterações?');

    // Busy refusal shows a short toast instead of refusing silently.
    const show = vi.spyOn(TestBed.inject(ToastService), 'show');
    fixture.componentInstance['busy'].set(true);
    expect(await firstValueFrom(fixture.componentInstance.requestLeaveConfirmation())).toBe(false);
    expect(show).toHaveBeenCalledWith('Aguarde o fim da gravação', { duration: 4000 });
  });

  it('associa os erros de reagendamento aos campos e foca a data na submissão inválida', async () => {
    const fixture = await render();
    fixture.componentInstance['rescheduling'].set(true);
    fixture.componentInstance['form'].setValue({
      startsAt: '',
      durationMinutes: 4,
      practitionerId: 'practitioner',
    });
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    html.querySelector<HTMLButtonElement>('form button[type="submit"]')!.click();
    fixture.detectChanges();
    const date = html.querySelector('[formcontrolname="startsAt"]')!;
    const duration = html.querySelector('[formcontrolname="durationMinutes"]')!;
    expect(date.getAttribute('aria-invalid')).toBe('true');
    expect(duration.getAttribute('aria-invalid')).toBe('true');
    const dateError = date.getAttribute('aria-describedby');
    const durationError = duration.getAttribute('aria-describedby');
    expect(dateError).not.toBe(durationError);
    expect(html.querySelector('#' + dateError)?.textContent).toContain('Indique a data e a hora');
    const message = html.querySelector('#' + durationError)!;
    expect(message.textContent).toContain('entre 5 e 480');
    expect(message.hasAttribute('role')).toBe(false);
    expect(document.activeElement).toBe(date);
    expect(api.reschedule).not.toHaveBeenCalled();
  });

  it('associa ao novo horário uma hora ambígua na mudança da hora', async () => {
    TestBed.inject(Session).user.update((user) => ({ ...user!, timeZone: 'Europe/Lisbon' }));
    const fixture = await render();
    fixture.componentInstance['rescheduling'].set(true);
    fixture.componentInstance['form'].setValue({
      startsAt: '2030-10-27T01:30',
      durationMinutes: 45,
      practitionerId: 'practitioner',
    });
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    html.querySelector<HTMLButtonElement>('form button[type="submit"]')!.click();
    fixture.detectChanges();
    const date = html.querySelector('[formcontrolname="startsAt"]')!;
    expect(date.getAttribute('aria-invalid')).toBe('true');
    expect(html.querySelector('#' + date.getAttribute('aria-describedby'))?.textContent).toContain(
      'mudança da hora',
    );
    expect(document.activeElement).toBe(date);
    expect(api.reschedule).not.toHaveBeenCalled();
  });

  it('associa o erro de valor integral ao campo e foca-o na submissão inválida', async () => {
    api.appointment.mockReturnValue(
      of({ ...details, appointment: { ...appointment, expectedPrice: undefined } }),
    );
    const fixture = await render();
    fixture.componentInstance.startPayment();
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    html.querySelector<HTMLButtonElement>('form button[type="submit"]')!.click();
    fixture.detectChanges();
    const amount = html.querySelector<HTMLInputElement>('[formcontrolname="amount"]')!;
    expect(amount.readOnly).toBe(true);
    expect(amount.getAttribute('aria-invalid')).toBe('true');
    const message = html.querySelector('#' + amount.getAttribute('aria-describedby'))!;
    expect(message.textContent).toContain('superior a zero');
    expect(message.hasAttribute('role')).toBe(false);
    expect(document.activeElement).toBe(amount);
    expect(html.querySelector('[formcontrolname="method"]')?.hasAttribute('aria-invalid')).toBe(
      false,
    );
  });

  it('confirma a libertação do tempo restante e atualiza a marcação sem alterar o pagamento', async () => {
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
    openMore(fixture);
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

  it('disponibiliza a conclusão quando chega a hora de início sem reabrir o diálogo', async () => {
    vi.useFakeTimers();
    const clock = vi.spyOn(Date, 'now').mockReturnValue(Date.parse('2030-01-07T09:59:00Z'));
    const active = TestBed.createComponent(AppointmentDetail);
    active.componentRef.setInput('id', 'appointment');
    active.detectChanges();
    await vi.advanceTimersByTimeAsync(0);
    active.detectChanges();
    flushSessionPacks();
    await vi.advanceTimersByTimeAsync(0);
    active.detectChanges();
    flushPreIntake();
    await vi.advanceTimersByTimeAsync(0);
    active.detectChanges();
    expect(active.nativeElement.textContent).not.toContain('Terminar agora e libertar agenda');
    expect(active.nativeElement.textContent).toContain('depois da hora de início');
    openMore(active);
    clock.mockReturnValue(Date.parse('2030-01-07T10:01:00Z'));
    await vi.advanceTimersByTimeAsync(15000);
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
    flushSessionPacks();
    await fixture.whenStable();
    fixture.detectChanges();

    await fixture.componentInstance.action('confirm');
    expect(api.transition).toHaveBeenLastCalledWith(updatedAppointment, 'confirm');
  });

  it('preserva o rascunho e só confirma o novo horário com a versão atual após 412', async () => {
    const fresh = {
      ...appointment,
      startsAt: '2030-01-07T11:30:00Z',
      endsAt: '2030-01-07T12:15:00Z',
      version: 3,
    };
    const response = new Subject<AppointmentDetails>();
    api.appointment.mockReturnValueOnce(of(details)).mockReturnValueOnce(response);
    api.reschedule
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 412 })))
      .mockReturnValueOnce(of({ ...fresh, version: 4 }));
    const fixture = await render();
    const page = fixture.componentInstance;
    const html = fixture.nativeElement as HTMLElement;
    page['rescheduling'].set(true);
    const draft = {
      startsAt: '2030-01-08T14:00',
      durationMinutes: 50,
      practitionerId: 'practitioner',
    };
    page['form'].setValue(draft);

    await page.reschedule();
    await page.reschedule();
    fixture.detectChanges();
    expect(api.reschedule).toHaveBeenCalledTimes(1);

    response.next({ ...details, appointment: fresh });
    response.complete();
    fixture.detectChanges();
    flushSessionPacks();
    flushPreIntake();
    expect(page['form'].getRawValue()).toEqual(draft);
    expect(html.querySelector('gf-alert[tone="warning"]')?.textContent).toContain('11:30');
    await page.reschedule();
    expect(api.reschedule).toHaveBeenCalledTimes(1);

    Array.from(html.querySelectorAll('button'))
      .find((button) => button.textContent?.includes('Confirmar novo horário'))!
      .click();
    await fixture.whenStable();
    expect(api.reschedule).toHaveBeenLastCalledWith(fresh, '2030-01-08T14:00:00Z', 50);
    flushSessionPacks();
  });

  function whatsappLink(fixture: { nativeElement: HTMLElement }) {
    return Array.from(
      fixture.nativeElement.querySelectorAll('a') as NodeListOf<HTMLAnchorElement>,
    ).find((a) => a.textContent?.includes('Confirmar por WhatsApp'));
  }

  it('destaca o pedido no fuso do gabinete e envia só o link no WhatsApp', async () => {
    TestBed.inject(Session).user.update((user) => ({ ...user!, timeZone: 'Atlantic/Azores' }));
    api.appointment.mockReturnValue(
      of({
        ...details,
        contact: { phone: '912 345 678', email: null },
        appointment: {
          ...appointment,
          confirmationToken: 'exemplo/a+b',
          rescheduleRequestedAt: '2030-01-05T00:15:00Z',
          rescheduleRequestNote: 'Prefiro sexta-feira.',
        },
      }),
    );
    const fixture = await render();
    const page = fixture.nativeElement as HTMLElement;
    const notice = page
      .querySelector('time[datetime="2030-01-05T00:15:00Z"]')!
      .closest('[role="status"]')!;
    expect(notice.textContent).toContain('Pedido de remarcação pelo cliente');
    expect(notice.textContent).toContain('04/01/2030');
    expect(notice.textContent).toContain('23:15');
    expect(notice.textContent).toContain('Prefiro sexta-feira.');
    expect(page.querySelector('gf-status')?.textContent).toContain('Agendada');
    const message = new URL(whatsappLink(fixture)!.href).searchParams.get('text');
    expect(message).toContain(`${document.location.origin}/confirmar/exemplo%2Fa%2Bb`);
    expect(message).not.toContain('Prefiro sexta-feira.');
  });

  it('oferece «Confirmar por WhatsApp» com link wa.me para uma marcação futura', async () => {
    api.appointment.mockReturnValue(
      of({
        ...details,
        contact: { phone: '912 345 678', email: null },
        appointment: {
          ...appointment,
          serviceName: 'Serviço Sigiloso X',
          administrativeNotes: 'Nota clínica confidencial',
        },
      }),
    );
    const fixture = await render();
    const link = whatsappLink(fixture)!;
    expect(link).toBeTruthy();
    const href = link.getAttribute('href')!;
    expect(href).toMatch(/^https:\/\/wa\.me\/351912345678\?text=/);
    expect(link.target).toBe('_blank');
    expect(link.getAttribute('rel')).toContain('noopener');
    expect(link.getAttribute('rel')).toContain('noreferrer');
    const message = decodeURIComponent(href.split('text=')[1]);
    expect(message).toContain('Cliente');
    expect(message).not.toContain('/confirmar/');
    expect(fixture.nativeElement.textContent).not.toContain('Pedido de remarcação pelo cliente');
    expect(message).not.toContain('Serviço Sigiloso X');
    expect(message).not.toContain('Nota clínica confidencial');
    // O botão de confirmação substitui o atalho genérico: nunca dois WhatsApp lado a lado.
    expect(fixture.nativeElement.querySelector('gf-whatsapp-contact')).toBeNull();
  });

  it('não oferece «Confirmar por WhatsApp» em marcações canceladas, concluídas, passadas ou já na receção', async () => {
    const cases: [string, Partial<Appointment>][] = [
      ['Cancelled', { status: 'Cancelled' as const }],
      ['Completed', { status: 'Completed' as const }],
      ['NoShow', { status: 'NoShow' as const }],
      ['passada', { startsAt: '2020-01-07T10:00:00Z', endsAt: '2020-01-07T10:45:00Z' }],
      ['Arrived', { attendance: 'Arrived' as const }],
      ['InService', { attendance: 'InService' as const }],
      ['pendingApproval', { pendingApproval: true }],
    ];
    for (const [label, patch] of cases) {
      api.appointment.mockReturnValue(
        of({
          ...details,
          contact: { phone: '912 345 678', email: null },
          appointment: { ...appointment, ...patch },
        }),
      );
      const fixture = await render();
      expect(whatsappLink(fixture), label).toBeUndefined();
      fixture.destroy();
    }
  });

  it('Reception nunca dispara GET /api/appointments/{id}/pre-intake', async () => {
    TestBed.inject(Session).user.set({
      id: 'reception',
      name: 'Receção',
      roles: ['Reception'],
      capabilities: ['Agenda.ReadTeam', 'Appointments.Manage', 'Patients.Manage', 'Slots.Search'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'UTC',
    });
    const fixture = await render({ flushPreIntake: false });
    expect(http.match((r) => r.url.includes('/pre-intake')).length).toBe(0);
    expect(fixture.nativeElement.querySelector('gf-appointment-pre-intake')).toBeNull();
  });

  it('Admin e Practitioner com clinicalAccessAuthorized disparam e exibem o painel', async () => {
    const preIntake = {
      id: 'pre-1',
      appointmentId: 'appointment',
      patientId: 'patient',
      mainReason: 'Dor lombar',
      allergiesOrContraindications: null,
      currentMedicationOrConditions: null,
      additionalNotes: null,
      consentAcceptedAtUtc: '2030-01-01T09:00:00Z',
      consentVersion: 'pre-intake-art9-v1',
      submittedAtUtc: '2030-01-01T09:00:00Z',
      updatedAtUtc: '2030-01-01T10:30:00Z',
    };

    const adminFixture = await render({ flushPreIntake: false });
    const adminReq = http.expectOne('/api/appointments/appointment/pre-intake');
    expect(adminReq.request.method).toBe('GET');
    adminReq.flush(preIntake);
    await adminFixture.whenStable();
    adminFixture.detectChanges();
    expect(adminFixture.nativeElement.textContent).toContain('Pré-ficha preenchida pelo cliente');
    expect(adminFixture.nativeElement.textContent).toContain('Dor lombar');

    adminFixture.destroy();
    TestBed.resetTestingModule();

    vi.clearAllMocks();
    api.appointment.mockReturnValue(
      of({ ...details, appointment: { ...appointment, clinicalAccessAuthorized: true } }),
    );
    TestBed.configureTestingModule({
      imports: [AppointmentDetail],
      providers: [
        provideRouter([]),
        { provide: ClinicApi, useValue: api },
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(Session).user.set({
      id: 'practitioner',
      name: 'Profissional',
      roles: ['Practitioner'],
      capabilities: ['Appointments.Manage', 'Agenda.ReadOwn'],
      practitionerId: 'practitioner',
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'UTC',
    });
    const practitionerFixture = TestBed.createComponent(AppointmentDetail);
    practitionerFixture.componentRef.setInput('id', 'appointment');
    practitionerFixture.detectChanges();
    await practitionerFixture.whenStable();
    practitionerFixture.detectChanges();
    const practitionerReq = http.expectOne('/api/appointments/appointment/pre-intake');
    practitionerReq.flush(preIntake);
    await practitionerFixture.whenStable();
    practitionerFixture.detectChanges();
    expect(practitionerFixture.nativeElement.textContent).toContain(
      'Pré-ficha preenchida pelo cliente',
    );
    expect(practitionerFixture.nativeElement.textContent).toContain('Dor lombar');
  });

  it('Reception com clinicalAccessAuthorized true não dispara GET /pre-intake', async () => {
    api.appointment.mockReturnValue(
      of({
        ...details,
        appointment: { ...appointment, clinicalAccessAuthorized: true },
      }),
    );
    TestBed.inject(Session).user.set({
      id: 'reception',
      name: 'Receção',
      roles: ['Reception'],
      capabilities: ['Agenda.ReadTeam', 'Appointments.Manage', 'Patients.Manage', 'Slots.Search'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'UTC',
    });
    const fixture = await render({ flushPreIntake: false });
    expect(http.match((r) => r.url.includes('/pre-intake')).length).toBe(0);
    expect(fixture.nativeElement.querySelector('gf-appointment-pre-intake')).toBeNull();
  });

  it('Practitioner sem acesso clínico efetivo não dispara GET /pre-intake', async () => {
    TestBed.inject(Session).user.set({
      id: 'practitioner',
      name: 'Profissional',
      roles: ['Practitioner'],
      capabilities: ['Appointments.Manage', 'Agenda.ReadOwn'],
      practitionerId: 'practitioner',
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'UTC',
    });
    const cases: [string, Partial<Appointment>][] = [
      ['clinicalAccessAuthorized false', { clinicalAccessAuthorized: false }],
      [
        'marcação de colega',
        { clinicalAccessAuthorized: true, practitionerId: 'other-practitioner' },
      ],
      ['Cancelled', { clinicalAccessAuthorized: true, status: 'Cancelled' as const }],
      ['pendingApproval', { clinicalAccessAuthorized: true, pendingApproval: true }],
    ];
    for (const [label, patch] of cases) {
      api.appointment.mockReturnValue(
        of({ ...details, appointment: { ...appointment, ...patch } }),
      );
      const fixture = await render({ flushPreIntake: false });
      expect(http.match((r) => r.url.includes('/pre-intake')).length, label).toBe(0);
      expect(fixture.nativeElement.querySelector('gf-appointment-pre-intake'), label).toBeNull();
      fixture.destroy();
    }
  });

  it('Papel misto Reception e Practitioner não dispara GET /pre-intake', async () => {
    api.appointment.mockReturnValue(
      of({
        ...details,
        appointment: { ...appointment, clinicalAccessAuthorized: true },
      }),
    );
    TestBed.inject(Session).user.set({
      id: 'mixed',
      name: 'Misto',
      roles: ['Reception', 'Practitioner'],
      capabilities: ['Agenda.ReadTeam', 'Appointments.Manage', 'Patients.Manage', 'Slots.Search'],
      practitionerId: 'practitioner',
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'UTC',
    });
    const fixture = await render({ flushPreIntake: false });
    expect(http.match((r) => r.url.includes('/pre-intake')).length).toBe(0);
    expect(fixture.nativeElement.querySelector('gf-appointment-pre-intake')).toBeNull();
  });

  it('Admin/Reception vê «Liquidar com pack» quando há pack elegível, envia POST com Idempotency-Key e mostra confirmação', async () => {
    const eligiblePack = {
      id: 'pack-1',
      name: 'Pack Fisioterapia',
      serviceId: 'service',
      serviceName: 'Marcação',
      grantedSessions: 10,
      consumedSessions: 4,
      remainingSessions: 6,
      status: 'Active' as const,
      purchasedAtUtc: '2030-01-01T10:00:00Z',
      expiresAtUtc: '2031-01-01T10:00:00Z',
      lowBalance: false,
      version: 1,
    };
    const fixture = await render({ packs: [eligiblePack] });

    const button = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((item) => item.textContent?.includes('Liquidar com pack'))!;
    expect(button).toBeTruthy();
    expect(button.textContent).toContain('6/10 rest.');

    button.click();
    fixture.detectChanges();

    const req = http.expectOne('/api/appointments/appointment/settle-pack');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ packId: 'pack-1' });
    expect(req.request.headers.get('Idempotency-Key')).toBeTruthy();

    req.flush({
      appointmentId: 'appointment',
      packId: 'pack-1',
      packName: 'Pack Fisioterapia',
      remainingSessions: 5,
      grantedSessions: 10,
      consumedSessions: 5,
    });
    await fixture.whenStable();
    fixture.detectChanges();

    flushSessionPacks();
    for (const refreshReq of http.match(
      (r) =>
        r.url.includes('/api/appointments/appointment') &&
        r.method === 'GET' &&
        r.url.includes('enrichXd'),
    )) {
      refreshReq.flush({
        ...details,
        appointment: { ...appointment, paymentRecorded: true },
      });
    }
    flushSessionPacks();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain(
      'Sessão descontada do pack — restam 5 de 10 sessões.',
    );
  });

  it('mostra o pack que vai ser descontado quando não é o primeiro da lista', async () => {
    const first = {
      id: 'pack-1',
      name: 'Pack A',
      serviceId: 'service',
      serviceName: 'Marcação',
      grantedSessions: 10,
      consumedSessions: 4,
      remainingSessions: 6,
      status: 'Active' as const,
      purchasedAtUtc: '2030-01-01T10:00:00Z',
      expiresAtUtc: '2031-01-01T10:00:00Z',
      lowBalance: false,
      version: 1,
    };
    const fixture = await render({ packs: [first] });
    const component = fixture.componentInstance;
    const only = component['packs']()[0];
    // The list and the selection arrive in the same render.
    component['packs'].set([only, { ...only, id: 'pack-2', name: 'Pack B' }]);
    component['selectedPackId'].set('pack-2');
    fixture.detectChanges();

    const select = fixture.nativeElement.querySelector('select.tabular-nums') as HTMLSelectElement;
    expect(select.options).toHaveLength(2);
    expect(select.value).toBe('pack-2');

    const second = { ...only, id: 'pack-2', name: 'Pack B' };
    component.reload();
    fixture.detectChanges();
    flushSessionPacks([only, second]);
    flushPreIntake();
    fixture.detectChanges();
    expect(component['selectedEligiblePack']()?.id).toBe('pack-2');

    component.reload();
    fixture.detectChanges();
    flushSessionPacks([only, { ...second, status: 'Exhausted' }]);
    flushPreIntake();
    fixture.detectChanges();
    expect(component['selectedEligiblePack']()?.id).toBe('pack-1');
  });

  it('Practitioner nunca dispara GET /api/session-packs/patients/...', async () => {
    TestBed.inject(Session).user.set({
      id: 'practitioner',
      name: 'Profissional',
      roles: ['Practitioner'],
      capabilities: ['Appointments.Manage', 'Agenda.ReadOwn'],
      practitionerId: 'practitioner',
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'UTC',
    });
    api.appointment.mockReturnValue(
      of({ ...details, appointment: { ...appointment, clinicalAccessAuthorized: true } }),
    );
    const fixture = await render({ flushPacks: false, flushPreIntake: false });
    expect(http.match((r) => r.url.includes('/session-packs/patients/')).length).toBe(0);
    expect(fixture.nativeElement.textContent).not.toContain('Liquidar com pack');
    flushPreIntake();
    await fixture.whenStable();
  });

  it('marcações já liquidadas, Cancelled, NoShow ou sem pack elegível não mostram o botão', async () => {
    const eligiblePack = {
      id: 'pack-1',
      name: 'Pack Fisioterapia',
      serviceId: 'service',
      serviceName: 'Marcação',
      grantedSessions: 10,
      consumedSessions: 4,
      remainingSessions: 6,
      status: 'Active' as const,
      purchasedAtUtc: '2030-01-01T10:00:00Z',
      expiresAtUtc: '2031-01-01T10:00:00Z',
      lowBalance: false,
      version: 1,
    };

    const cases: [string, Partial<Appointment>, unknown[]][] = [
      ['paymentRecorded', { paymentRecorded: true }, [eligiblePack]],
      ['Cancelled', { status: 'Cancelled' as const }, [eligiblePack]],
      ['NoShow', { status: 'NoShow' as const }, [eligiblePack]],
      ['sem pack elegível', {}, []],
    ];

    for (const [label, patch, packs] of cases) {
      api.appointment.mockReturnValue(
        of({ ...details, appointment: { ...appointment, ...patch } }),
      );
      const fixture = await render({ packs });
      expect(
        Array.from(
          fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
        ).some((item) => item.textContent?.includes('Liquidar com pack')),
        label,
      ).toBe(false);
      fixture.destroy();
    }
  });

  it('Reception vê o botão e envia POST de liquidação com pack', async () => {
    TestBed.inject(Session).user.set({
      id: 'reception',
      name: 'Receção',
      roles: ['Reception'],
      capabilities: ['Agenda.ReadTeam', 'Appointments.Manage', 'Patients.Manage', 'Slots.Search'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'UTC',
    });
    const eligiblePack = {
      id: 'pack-1',
      name: 'Pack Fisioterapia',
      serviceId: 'service',
      serviceName: 'Marcação',
      grantedSessions: 10,
      consumedSessions: 4,
      remainingSessions: 6,
      status: 'Active' as const,
      purchasedAtUtc: '2030-01-01T10:00:00Z',
      expiresAtUtc: '2031-01-01T10:00:00Z',
      lowBalance: false,
      version: 1,
    };
    const fixture = await render({ packs: [eligiblePack] });

    const button = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((item) => item.textContent?.includes('Liquidar com pack'))!;
    expect(button).toBeTruthy();
    button.click();
    fixture.detectChanges();

    const req = http.expectOne('/api/appointments/appointment/settle-pack');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ packId: 'pack-1' });
    expect(req.request.headers.get('Idempotency-Key')).toBeTruthy();
    req.flush({
      appointmentId: 'appointment',
      packId: 'pack-1',
      packName: 'Pack Fisioterapia',
      remainingSessions: 5,
      grantedSessions: 10,
      consumedSessions: 5,
    });
    await fixture.whenStable();
    flushSessionPacks();
    for (const refreshReq of http.match(
      (r) =>
        r.url.includes('/api/appointments/appointment') &&
        r.method === 'GET' &&
        r.url.includes('enrichXd'),
    )) {
      refreshReq.flush({
        ...details,
        appointment: { ...appointment, paymentRecorded: true },
      });
    }
    flushSessionPacks();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Sessão descontada do pack');
  });

  it('reutiliza a mesma Idempotency-Key em retry, incluindo após reload()', async () => {
    const eligiblePack = {
      id: 'pack-1',
      name: 'Pack Fisioterapia',
      serviceId: 'service',
      serviceName: 'Marcação',
      grantedSessions: 10,
      consumedSessions: 4,
      remainingSessions: 6,
      status: 'Active' as const,
      purchasedAtUtc: '2030-01-01T10:00:00Z',
      expiresAtUtc: '2031-01-01T10:00:00Z',
      lowBalance: false,
      version: 1,
    };
    const fixture = await render({ packs: [eligiblePack] });

    const settleButton = () =>
      Array.from(
        fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
      ).find((item) => item.textContent?.includes('Liquidar com pack'))!;

    settleButton().click();
    fixture.detectChanges();
    const firstReq = http.expectOne('/api/appointments/appointment/settle-pack');
    const key = firstReq.request.headers.get('Idempotency-Key');
    expect(key).toBeTruthy();
    firstReq.flush({ message: 'erro temporário' }, { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();
    fixture.detectChanges();

    const reloadBtn = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((b) => b.textContent?.includes('Atualizar dados da marcação'))!;
    reloadBtn.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    flushSessionPacks([eligiblePack]);
    await fixture.whenStable();
    fixture.detectChanges();

    settleButton().click();
    fixture.detectChanges();
    const retryReq = http.expectOne('/api/appointments/appointment/settle-pack');
    expect(retryReq.request.headers.get('Idempotency-Key')).toBe(key);
    retryReq.flush({
      appointmentId: 'appointment',
      packId: 'pack-1',
      packName: 'Pack Fisioterapia',
      remainingSessions: 5,
      grantedSessions: 10,
      consumedSessions: 5,
    });
    await fixture.whenStable();
    flushSessionPacks();
    for (const refreshReq of http.match(
      (r) =>
        r.url.includes('/api/appointments/appointment') &&
        r.method === 'GET' &&
        r.url.includes('enrichXd'),
    )) {
      refreshReq.flush({
        ...details,
        appointment: { ...appointment, paymentRecorded: true },
      });
    }
    flushSessionPacks();
    await fixture.whenStable();
    fixture.detectChanges();
  });

  it('mostra erro de conflito 409 e limpa a tentativa para permitir nova chave', async () => {
    const eligiblePack = {
      id: 'pack-1',
      name: 'Pack Fisioterapia',
      serviceId: 'service',
      serviceName: 'Marcação',
      grantedSessions: 10,
      consumedSessions: 4,
      remainingSessions: 6,
      status: 'Active' as const,
      purchasedAtUtc: '2030-01-01T10:00:00Z',
      expiresAtUtc: '2031-01-01T10:00:00Z',
      lowBalance: false,
      version: 1,
    };
    const fixture = await render({ packs: [eligiblePack] });

    const settleButton = () =>
      Array.from(
        fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
      ).find((item) => item.textContent?.includes('Liquidar com pack'))!;

    settleButton().click();
    fixture.detectChanges();
    const firstReq = http.expectOne('/api/appointments/appointment/settle-pack');
    const firstKey = firstReq.request.headers.get('Idempotency-Key');
    firstReq.flush({ message: 'conflito' }, { status: 409, statusText: 'Conflict' });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain(
      'A marcação já está liquidada ou não pode ser liquidada com pack.',
    );

    settleButton().click();
    fixture.detectChanges();
    const secondReq = http.expectOne('/api/appointments/appointment/settle-pack');
    expect(secondReq.request.headers.get('Idempotency-Key')).not.toBe(firstKey);
    secondReq.flush({ message: 'conflito' }, { status: 409, statusText: 'Conflict' });
    await fixture.whenStable();
    fixture.detectChanges();
  });

  it('mostra aviso de renovação quando o pack fica com 2 ou menos sessões', async () => {
    const eligiblePack = {
      id: 'pack-1',
      name: 'Pack Fisioterapia',
      serviceId: 'service',
      serviceName: 'Marcação',
      grantedSessions: 10,
      consumedSessions: 8,
      remainingSessions: 3,
      status: 'Active' as const,
      purchasedAtUtc: '2030-01-01T10:00:00Z',
      expiresAtUtc: '2031-01-01T10:00:00Z',
      lowBalance: true,
      version: 1,
    };
    const fixture = await render({ packs: [eligiblePack] });

    const button = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((item) => item.textContent?.includes('Liquidar com pack'))!;
    button.click();
    fixture.detectChanges();

    const req = http.expectOne('/api/appointments/appointment/settle-pack');
    req.flush({
      appointmentId: 'appointment',
      packId: 'pack-1',
      packName: 'Pack Fisioterapia',
      remainingSessions: 2,
      grantedSessions: 10,
      consumedSessions: 9,
    });
    await fixture.whenStable();
    flushSessionPacks();
    for (const refreshReq of http.match(
      (r) =>
        r.url.includes('/api/appointments/appointment') &&
        r.method === 'GET' &&
        r.url.includes('enrichXd'),
    )) {
      refreshReq.flush({
        ...details,
        appointment: { ...appointment, paymentRecorded: true },
      });
    }
    flushSessionPacks();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('restam 2 de 10');
    expect(fixture.nativeElement.textContent).toContain('Saldo baixo: considere renovar o pack.');
  });

  it('exclui packs Expired, Exhausted ou de outro serviço da elegibilidade', async () => {
    const base = {
      name: 'Pack',
      serviceName: 'Marcação',
      grantedSessions: 10,
      consumedSessions: 4,
      remainingSessions: 6,
      purchasedAtUtc: '2030-01-01T10:00:00Z',
      expiresAtUtc: '2031-01-01T10:00:00Z',
      lowBalance: false,
      version: 1,
    };
    const packs = [
      { ...base, id: 'p-expired', serviceId: 'service', status: 'Expired' as const },
      {
        ...base,
        id: 'p-exhausted',
        serviceId: 'service',
        status: 'Exhausted' as const,
        remainingSessions: 0,
      },
      { ...base, id: 'p-other', serviceId: 'other-service', status: 'Active' as const },
    ];

    const fixture = await render({ packs });
    expect(
      Array.from(
        fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
      ).some((item) => item.textContent?.includes('Liquidar com pack')),
    ).toBe(false);
  });

  it('deixa de mostrar pagamento registado ou alerta de pack após cancelar marcação com sessão devolvida', async () => {
    const eligiblePack = {
      id: 'pack-1',
      name: 'Pack Fisioterapia',
      serviceId: 'service',
      serviceName: 'Marcação',
      grantedSessions: 10,
      consumedSessions: 4,
      remainingSessions: 6,
      status: 'Active' as const,
      purchasedAtUtc: '2030-01-01T10:00:00Z',
      expiresAtUtc: '2031-01-01T10:00:00Z',
      lowBalance: false,
      version: 1,
    };
    api.transition.mockReturnValue(
      of({ ...appointment, status: 'Cancelled' as const, paymentRecorded: false, version: 2 }),
    );
    const fixture = await render({ packs: [eligiblePack] });

    const settleButton = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((item) => item.textContent?.includes('Liquidar com pack'))!;
    settleButton.click();
    fixture.detectChanges();

    http.expectOne('/api/appointments/appointment/settle-pack').flush({
      appointmentId: 'appointment',
      packId: 'pack-1',
      packName: 'Pack Fisioterapia',
      remainingSessions: 5,
      grantedSessions: 10,
      consumedSessions: 5,
    });
    await fixture.whenStable();
    flushSessionPacks();
    for (const refreshReq of http.match(
      (r) =>
        r.url.includes('/api/appointments/appointment') &&
        r.method === 'GET' &&
        r.url.includes('enrichXd'),
    )) {
      refreshReq.flush({
        ...details,
        appointment: { ...appointment, paymentRecorded: true },
      });
    }
    flushSessionPacks();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Sessão descontada do pack');

    openMore(fixture);
    const cancelButton = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((item) => item.textContent?.includes('Cancelar marcação'))!;
    cancelButton.click();
    fixture.detectChanges();
    const [, confirmCancel] = Array.from(
      fixture.nativeElement.querySelectorAll(
        '.confirmation button',
      ) as NodeListOf<HTMLButtonElement>,
    );
    confirmCancel.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).not.toContain('Pagamento registado');
    expect(fixture.nativeElement.textContent).not.toContain('Sessão descontada do pack');
  });

  it('mostra o resultado do aviso automático após cancelar e oferece contacto manual quando não há envio', async () => {
    api.appointment.mockReturnValue(
      of({
        ...details,
        contact: { phone: '+351912345678', email: null },
      }),
    );
    api.transition.mockReturnValue(
      of({
        ...appointment,
        status: 'Cancelled' as const,
        version: 2,
        notice: { channel: 'sms' as const, status: 'none' as const, reason: 'opted_out' },
      }),
    );
    const fixture = await render();
    const html = fixture.nativeElement as HTMLElement;

    openMore(fixture);
    Array.from(html.querySelectorAll<HTMLButtonElement>('#appointment-more-actions button'))
      .find((b) => b.textContent?.includes('Cancelar marcação'))!
      .click();
    fixture.detectChanges();
    const [, confirmCancel] = Array.from(
      html.querySelectorAll<HTMLButtonElement>('.confirmation button'),
    );
    confirmCancel.click();
    await fixture.whenStable();
    fixture.detectChanges();

    const alert = html.querySelector<HTMLElement>('[data-appointment-notice]');
    expect(alert).not.toBeNull();
    expect(alert?.textContent).toContain(
      'Sem aviso automático: o cliente recusou avisos automáticos. Contacte o cliente.',
    );
    expect(alert?.querySelector('a[href="tel:+351912345678"]')).not.toBeNull();
    expect(alert?.querySelector('a[href="https://wa.me/351912345678"]')).not.toBeNull();
  });

  it('mostra «Reagendar» nas ações visíveis, permite trocar de profissional e anuncia SMS agendado', async () => {
    api.reschedule.mockReturnValue(
      of({
        ...appointment,
        practitionerId: 'practitioner-2',
        practitionerName: 'Bruno',
        startsAt: '2030-01-08T14:00:00Z',
        endsAt: '2030-01-08T14:45:00Z',
        version: 2,
        notice: { channel: 'sms' as const, status: 'scheduled' as const, reason: null },
      }),
    );
    const fixture = await render();
    const html = fixture.nativeElement as HTMLElement;

    const rescheduleBtn = Array.from(
      html.querySelectorAll<HTMLButtonElement>('.action-grid button'),
    ).find((b) => b.textContent?.trim() === 'Reagendar');
    expect(rescheduleBtn).toBeTruthy();

    openMore(fixture);
    expect(
      Array.from(html.querySelectorAll<HTMLButtonElement>('#appointment-more-actions button')).some(
        (b) => b.textContent?.trim() === 'Reagendar',
      ),
    ).toBe(false);

    rescheduleBtn!.click();
    await fixture.whenStable();
    fixture.detectChanges();

    const select = html.querySelector<HTMLSelectElement>(
      'select[formControlName="practitionerId"]',
    );
    expect(select).not.toBeNull();
    expect(Array.from(select!.options, (opt) => opt.textContent?.trim())).toEqual(['Ana', 'Bruno']);

    fixture.componentInstance['form'].patchValue({
      startsAt: '2030-01-08T14:00',
      durationMinutes: 45,
      practitionerId: 'practitioner-2',
    });
    await fixture.componentInstance.reschedule();
    fixture.detectChanges();

    expect(api.reschedule).toHaveBeenCalledWith(
      appointment,
      '2030-01-08T14:00:00Z',
      45,
      'practitioner-2',
    );
    const alert = html.querySelector<HTMLElement>('[data-appointment-notice]');
    expect(alert?.textContent).toContain('Aviso por SMS agendado.');
    expect(html.textContent).toContain('Bruno');
  });

  it('oculta a escolha de profissional ao reagendar quando o utilizador só gere a própria agenda', async () => {
    TestBed.inject(Session).user.update((user) => ({
      ...user!,
      roles: ['Practitioner'],
      capabilities: ['Appointments.Manage', 'Agenda.ReadOwn'],
      practitionerId: 'practitioner',
    }));
    const fixture = await render();
    const html = fixture.nativeElement as HTMLElement;

    Array.from(html.querySelectorAll<HTMLButtonElement>('.action-grid button'))
      .find((b) => b.textContent?.trim() === 'Reagendar')!
      .click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(html.querySelector('select[formControlName="practitionerId"]')).toBeNull();
    expect(api.practitioners).not.toHaveBeenCalled();
  });

  describe('troca de marcação com mutação em voo', () => {
    const otherDetails: AppointmentDetails = {
      ...details,
      appointment: {
        ...appointment,
        id: 'appointment-b',
        patientId: 'patient-b',
        patientName: 'Outra cliente',
        version: 4,
      },
    };

    function mockSwitch() {
      api.appointment.mockImplementation((id: string) =>
        of(id === 'appointment-b' ? otherDetails : details),
      );
    }

    async function switchToB(fixture: Awaited<ReturnType<typeof render>>) {
      fixture.componentRef.setInput('id', 'appointment-b');
      fixture.detectChanges();
      await fixture.whenStable();
      fixture.detectChanges();
      flushSessionPacks();
      flushPreIntake();
      await fixture.whenStable();
      fixture.detectChanges();
      flushSessionPacks();
      flushPreIntake();
    }

    function expectStillOnB(fixture: Awaited<ReturnType<typeof render>>) {
      const page = fixture.componentInstance;
      expect(page['data']()?.appointment.id).toBe('appointment-b');
      expect(page['data']()?.appointment.version).toBe(4);
      expect(page['announcement']()).toBe('');
      expect(page['error']()).toBe('');
      expect(page['busy']()).toBe(false);
    }

    it('não deixa o registo de chegada de A sobrescrever B nem libertar o busy de B', async () => {
      const pendingAttendance = new Subject<Appointment>();
      api.attendance.mockReturnValue(pendingAttendance);
      mockSwitch();
      const fixture = await render();
      const page = fixture.componentInstance;

      const attendance = page.recordAttendance('Arrived');
      expect(page['busy']()).toBe(true);
      await switchToB(fixture);
      expect(page['busy']()).toBe(false);

      const pendingAction = new Subject<Appointment>();
      api.transition.mockReturnValue(pendingAction);
      const action = page.action('confirm');
      expect(page['busy']()).toBe(true);

      pendingAttendance.next({ ...appointment, attendance: 'Arrived', version: 2 });
      await attendance;
      fixture.detectChanges();
      expect(page['data']()?.appointment.id).toBe('appointment-b');
      expect(page['busy']()).toBe(true);

      pendingAction.next({
        ...otherDetails.appointment,
        status: 'Confirmed',
        version: 5,
      });
      await action;
      fixture.detectChanges();
      expect(page['data']()?.appointment.status).toBe('Confirmed');
      expect(page['busy']()).toBe(false);
    });

    it('não aplica o erro de uma ação de A à marcação B', async () => {
      const pending = new Subject<Appointment>();
      api.transition.mockReturnValue(pending);
      mockSwitch();
      const fixture = await render();
      const page = fixture.componentInstance;

      const action = page.action('cancel');
      await switchToB(fixture);

      pending.error(new HttpErrorResponse({ status: 500 }));
      await action;
      fixture.detectChanges();
      expectStillOnB(fixture);
    });

    it('não aplica a liquidação gratuita de A à marcação B', async () => {
      const pending = new Subject<Appointment>();
      api.settleFreeAppointment.mockReturnValue(pending);
      mockSwitch();
      const fixture = await render();
      const page = fixture.componentInstance;

      const settle = page.settleFree();
      await switchToB(fixture);

      pending.next({ ...appointment, paymentRecorded: true, version: 2 });
      await settle;
      fixture.detectChanges();
      expectStillOnB(fixture);
      expect(page['data']()?.appointment.paymentRecorded).toBeFalsy();
    });

    it('não aplica a autorização clínica de A à marcação B', async () => {
      const pending = new Subject<Appointment>();
      api.authorizeClinicalAccess.mockReturnValue(pending);
      mockSwitch();
      const fixture = await render();
      const page = fixture.componentInstance;

      const authorize = page.authorizeClinicalAccess();
      await switchToB(fixture);

      pending.next({ ...appointment, clinicalAccessAuthorized: true, version: 2 });
      await authorize;
      fixture.detectChanges();
      expectStillOnB(fixture);
      expect(page['data']()?.appointment.clinicalAccessAuthorized).toBe(false);
    });

    it('ignora a mutação da primeira visita a A quando se regressa a A (ABA)', async () => {
      const freshA: AppointmentDetails = {
        ...details,
        appointment: { ...appointment, version: 9 },
      };
      api.appointment.mockImplementation((id: string) =>
        of(id === 'appointment-b' ? otherDetails : freshA),
      );
      const pendingAttendance = new Subject<Appointment>();
      api.attendance.mockReturnValue(pendingAttendance);
      const fixture = await render();
      const page = fixture.componentInstance;

      const stale = page.recordAttendance('Arrived');
      await switchToB(fixture);
      // Back to A: same id, but a newer load generation and fresh server data.
      fixture.componentRef.setInput('id', 'appointment');
      fixture.detectChanges();
      await fixture.whenStable();
      fixture.detectChanges();
      flushSessionPacks();
      flushPreIntake();
      await fixture.whenStable();
      fixture.detectChanges();
      expect(page['data']()?.appointment.version).toBe(9);

      const pendingAction = new Subject<Appointment>();
      api.transition.mockReturnValue(pendingAction);
      const action = page.action('confirm');
      expect(page['busy']()).toBe(true);

      pendingAttendance.next({ ...appointment, attendance: 'Arrived', version: 2 });
      await stale;
      fixture.detectChanges();
      expect(page['data']()?.appointment.version).toBe(9);
      expect(page['busy']()).toBe(true);

      pendingAction.next({ ...freshA.appointment, status: 'Confirmed', version: 10 });
      await action;
      fixture.detectChanges();
      expect(page['data']()?.appointment.version).toBe(10);
      expect(page['busy']()).toBe(false);
    });

    it('não deixa o registo de A libertar o busy da liquidação com pack pendente em B', async () => {
      const eligiblePack = {
        id: 'pack-1',
        name: 'Pack Fisioterapia',
        serviceId: 'service',
        serviceName: 'Marcação',
        grantedSessions: 10,
        consumedSessions: 4,
        remainingSessions: 6,
        status: 'Active' as const,
        purchasedAtUtc: '2030-01-01T10:00:00Z',
        expiresAtUtc: '2031-01-01T10:00:00Z',
        lowBalance: false,
        version: 1,
      };
      const pendingAttendance = new Subject<Appointment>();
      api.attendance.mockReturnValue(pendingAttendance);
      mockSwitch();
      const fixture = await render();
      const page = fixture.componentInstance;

      const attendance = page.recordAttendance('Arrived');
      expect(page['busy']()).toBe(true);

      fixture.componentRef.setInput('id', 'appointment-b');
      fixture.detectChanges();
      await fixture.whenStable();
      fixture.detectChanges();
      flushSessionPacks([eligiblePack]);
      flushPreIntake();
      await fixture.whenStable();
      fixture.detectChanges();
      flushSessionPacks([eligiblePack]);
      flushPreIntake();
      await fixture.whenStable();
      fixture.detectChanges();
      expect(page['data']()?.appointment.id).toBe('appointment-b');

      page.settleWithPack();
      expect(page['busy']()).toBe(true);
      const settleRequest = http.expectOne('/api/appointments/appointment-b/settle-pack');

      pendingAttendance.next({ ...appointment, attendance: 'Arrived', version: 2 });
      await attendance;
      fixture.detectChanges();
      expect(page['data']()?.appointment.id).toBe('appointment-b');
      expect(page['busy']()).toBe(true);

      settleRequest.flush({
        appointmentId: 'appointment-b',
        packId: 'pack-1',
        packName: 'Pack Fisioterapia',
        remainingSessions: 5,
        grantedSessions: 10,
        consumedSessions: 5,
      });
      await fixture.whenStable();
      fixture.detectChanges();
      flushSessionPacks();
      flushPreIntake();
      await fixture.whenStable();
      fixture.detectChanges();
      expect(page['busy']()).toBe(false);
    });

    it('limpa o talão de pagamento de A ao trocar para B', async () => {
      mockSwitch();
      const fixture = await render();
      const page = fixture.componentInstance;
      page['paymentTicket'].set({
        patientName: 'Cliente',
        serviceName: 'Marcação',
        amount: 35,
        paymentMethod: 'Cash',
        notes: '',
        date: '01/12/2029 10:00',
        operator: 'Admin',
      });
      expect(page['paymentTicket']()).not.toBeNull();

      fixture.componentRef.setInput('id', 'appointment-b');
      fixture.detectChanges();
      expect(page['paymentTicket']()).toBeNull();

      await fixture.whenStable();
      fixture.detectChanges();
      flushSessionPacks();
      flushPreIntake();
      await fixture.whenStable();
      fixture.detectChanges();
      expect(page['paymentTicket']()).toBeNull();
    });

    it('não deixa practitionersLoading preso ao trocar de marcação durante a carga', async () => {
      const pendingPractitioners = new Subject<Practitioner[]>();
      api.practitioners.mockReturnValue(pendingPractitioners);
      mockSwitch();
      const fixture = await render();
      const page = fixture.componentInstance;

      page['startReschedule']();
      expect(page['practitionersLoading']()).toBe(true);

      await switchToB(fixture);
      pendingPractitioners.next([{ id: 'practitioner', name: 'Ana', active: true }]);
      pendingPractitioners.complete();
      await fixture.whenStable();
      fixture.detectChanges();

      expect(page['practitionersLoading']()).toBe(false);
      expect(page['practitioners']()).toHaveLength(1);
    });

    it('não recarrega a marcação quando o pagamento resolve depois de o detalhe ser destruído', async () => {
      const payment = {
        id: 'receipt',
        appointmentId: appointment.id,
        patientId: appointment.patientId,
        type: 'Income',
        amount: 35,
        method: 'Cash',
        description: 'Recebimento da consulta',
        createdAt: '2029-12-01T10:00:00Z',
        createdBy: 'admin',
      };
      const pendingPayment = new Subject<typeof payment>();
      api.addCashMovement.mockReturnValue(pendingPayment);
      const fixture = await render();
      const page = fixture.componentInstance;
      page.startPayment();
      const submitting = page.submitPayment();
      expect(api.appointment).toHaveBeenCalledTimes(1);

      fixture.destroy();
      pendingPayment.next(payment);
      pendingPayment.complete();
      await submitting;

      expect(api.appointment).toHaveBeenCalledTimes(1);
    });
  });
});
