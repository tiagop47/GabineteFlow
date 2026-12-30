import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { Title } from '@angular/platform-browser';
import { of, Subject, throwError } from 'rxjs';
import { addDays, today } from '../../core/clinic-time';
import { PublicCrashState } from '../../core/public-error-handler';
import { OnlineBookingApi, OnlineBookingReceipt, PublicSlot } from './online-booking-api';
import { encodeBookingResume } from './booking-resume';
import { PublicBooking } from './public-booking';

describe('Marcação online para o cliente', () => {
  let fixture: ComponentFixture<PublicBooking>;
  const api = { page: vi.fn(), slots: vi.fn(), request: vi.fn(), home: vi.fn() };
  const slot: PublicSlot = {
    practitionerId: 'ana',
    practitionerName: 'Ana',
    startsAt: '2026-11-01T09:00:00Z',
    endsAt: '2026-11-01T09:30:00Z',
  };
  const receipt: OnlineBookingReceipt = {
    ...slot,
    reference: 'ABC12345',
    serviceName: 'Avaliação',
  };
  const contact = { name: 'Maria Silva', phone: '+351912345678', email: 'maria@example.test' };
  const portalSession = '/api/patient-portal/session/gabinete';
  const text = () => (fixture.nativeElement as HTMLElement).textContent ?? '';
  const buttons = () =>
    Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button'));
  const click = (label: string) => {
    const button =
      buttons().find((b) => b.textContent?.trim() === label) ??
      buttons().find((b) => b.textContent?.includes(label));
    expect(button, label).toBeDefined();
    button!.click();
    fixture.detectChanges();
  };
  const dayArrow = (label: string) =>
    buttons().find((b) => b.getAttribute('aria-label') === label) as HTMLButtonElement;
  // The review step submits through the form's submit event, like a real browser does.
  function submitBooking(): Event {
    const form = fixture.nativeElement.querySelector('form') as HTMLFormElement;
    const event = new Event('submit', { bubbles: true, cancelable: true });
    form.dispatchEvent(event);
    fixture.detectChanges();
    return event;
  }
  const settle = async () => {
    await new Promise((resolve) => setTimeout(resolve, 0));
    await fixture.whenStable();
    fixture.detectChanges();
  };
  function fill(name: string, value: string) {
    const field = fixture.nativeElement.querySelector(
      `[formcontrolname="${name}"]`,
    ) as HTMLInputElement;
    field.value = value;
    field.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  }
  function selectCountry(code: string) {
    const field = fixture.nativeElement.querySelector(
      '[formcontrolname="countryCode"]',
    ) as HTMLSelectElement;
    field.value = code;
    field.dispatchEvent(new Event('change'));
    fixture.detectChanges();
  }
  async function openIdentification(
    authenticated = true,
    contact = null as { name: string | null; phone: string | null; email: string | null } | null,
  ) {
    click('Avaliação');
    await settle();
    click('09:00');
    click('Continuar');
    await settle();
    const http = TestBed.inject(HttpTestingController);
    const req = http.expectOne('/api/patient-portal/session/gabinete');
    if (authenticated) req.flush({ token: 'portal-csrf', ...(contact ? { contact } : {}) });
    else req.flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();
  }

  async function review(authenticated = true) {
    await openIdentification(authenticated);
    fill('name', '  Maria Silva  ');
    fill('phone', '+351 912 345 678');
    fixture.nativeElement
      .querySelector('form')
      .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle();
    // Consent is only asked once, on the review step.
    const consent = fixture.nativeElement.querySelector(
      'input[type="checkbox"]',
    ) as HTMLInputElement;
    consent?.click();
    fixture.detectChanges();
  }
  beforeEach(async () => {
    vi.resetAllMocks();
    sessionStorage.clear();
    api.page.mockReturnValue(
      of({
        clinicName: 'Gabinete',
        timeZone: 'Europe/Lisbon',
        intro: null,
        privacyNotice: 'O responsável é o Gabinete de teste.',
        minNoticeHours: 0,
        maxDaysAhead: 30,
        services: [{ id: 'service', name: 'Avaliação', durationMinutes: 30 }],
        practitioners: [
          { id: 'ana', name: 'Ana' },
          { id: 'rui', name: 'Rui' },
        ],
      }),
    );
    api.home.mockReturnValue(of({ contacts: { phone: '+351 210 000 100' } }));
    api.slots.mockReturnValue(of([slot]));
    api.request.mockReturnValue(of(receipt));
    TestBed.configureTestingModule({
      imports: [PublicBooking],
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: OnlineBookingApi, useValue: api },
      ],
    });
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.detectChanges();
    await settle();
  });
  afterEach(() => fixture.destroy());

  it('mostra no comprovativo quem confirma o pedido e o telefone público para o alterar', async () => {
    fixture.componentRef.setInput('conta', '1');
    fixture.detectChanges();
    await review();
    submitBooking();
    const http = TestBed.inject(HttpTestingController);
    const endpoint = '/api/patient-portal/session/gabinete';
    http.expectOne(endpoint).flush({ token: 'portal-csrf' });
    await new Promise((resolve) => setTimeout(resolve, 0));
    const request = http.expectOne(endpoint + '/requests');
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('X-CSRF-TOKEN')).toBe('portal-csrf');
    expect(request.request.headers.get('Idempotency-Key')).toBeTruthy();
    expect(request.request.body).not.toHaveProperty('ownerId');
    request.flush(receipt);
    await settle();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('gf-booking-receipt')?.textContent).toContain(
      'Gabinete vai contactar por telefone para confirmar o pedido.',
    );
    const contactLine = root.querySelector('gf-booking-receipt gf-booking-contact-line')!;
    expect(contactLine.textContent).toContain('Para cancelar ou alterar, contacte');
    expect(contactLine.querySelector('a')?.getAttribute('href')).toBe('tel:+351210000100');
    const history = fixture.nativeElement.querySelector('a[href="/marcar/gabinete/conta"]');
    expect(history?.textContent?.trim()).toBe('Ver os meus pedidos');
    expect(api.request).not.toHaveBeenCalled();
    http.verify();
  });

  it('apresenta o aviso do gabinete antes de introduzir os contactos', async () => {
    await openIdentification(true);
    const root = fixture.nativeElement as HTMLElement;
    const summary = root.querySelector('summary')!;
    expect(summary.textContent).toContain('Privacidade e cookies');
    expect(
      summary.compareDocumentPosition(root.querySelector('input[formcontrolname="name"]')!),
    ).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
    expect(summary.parentElement?.textContent).toContain('O responsável é o Gabinete de teste.');
    expect(summary.parentElement?.textContent).toContain('Cookies e armazenamento');
  });

  it('omite o campo website dos dados de contacto', async () => {
    await openIdentification();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('input[formcontrolname="email"]')).not.toBeNull();
    expect(root.querySelector('input[formcontrolname="website"]')).toBeNull();
  });

  it('aceita o telemóvel escrito com espaços sem acusar erro ao sair do campo', () => {
    const phone = fixture.componentInstance['form'].controls.phone;
    for (const valid of ['912 789 456', '912789456', '+351 912 789 456', '(+44) 20-7946-0958'])
      expect(phone.setValue(valid) ?? phone.valid, valid).toBe(true);
    for (const invalid of ['91278945', '912 789 4567', 'telemóvel', '+351'])
      expect(phone.setValue(invalid) ?? phone.valid, invalid).toBe(false);
  });

  it('não apresenta pesquisa inútil de dias quando o gabinete não publicou a disponibilidade da equipa', async () => {
    fixture.destroy();
    const page = api.page.mock.results[0].value;
    page.subscribe((value: object) =>
      api.page.mockReturnValue(of({ ...value, practitioners: [] })),
    );
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'sem-horarios');
    fixture.detectChanges();
    await settle();
    expect(text()).toContain('Marcação online indisponível');
    const links = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll<HTMLAnchorElement>(
        'a[href="/g/sem-horarios"]',
      ),
    );
    expect(links.some((a) => a.textContent?.includes('Ver página inicial'))).toBe(true);
    expect(fixture.nativeElement.querySelector('input[type="date"]')).toBeNull();
    expect(api.slots).not.toHaveBeenCalled();
    expect(buttons()).toHaveLength(0);
  });

  it('guia até à revisão, normaliza contactos e mostra comprovativo pendente após autenticação', async () => {
    expect(api.slots).not.toHaveBeenCalled();
    await review();
    expect(text()).toContain('Maria Silva');
    expect(text()).toContain('+351912345678');
    const http = TestBed.inject(HttpTestingController);
    submitBooking();
    http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'portal-csrf' });
    await settle();
    const req = http.expectOne('/api/patient-portal/session/gabinete/requests');
    expect(req.request.method).toBe('POST');
    expect(req.request.headers.get('X-CSRF-TOKEN')).toBe('portal-csrf');
    expect(req.request.headers.get('Idempotency-Key')).toBeTruthy();
    expect(req.request.body).toEqual(
      expect.objectContaining({
        name: 'Maria Silva',
        phone: '+351912345678',
        practitionerId: 'ana',
        consent: true,
        website: '',
      }),
    );
    req.flush(receipt);
    await settle();
    expect(text()).toContain('ABC12345');
    expect(text()).toContain('Aguarda confirmação');
    expect(text()).toContain('O horário fica reservado após aprovação.');
    expect(text()).toContain('Não foi enviado qualquer email ou SMS');
    expect(buttons().some((b) => b.textContent?.includes('Enviar pedido'))).toBe(false);
  });
  it.each([
    ['telefone', '+351', '923 456 789', '+351923456789'],
    ['indicativo', '+34', '912 345 678', '+34912345678'],
    ['telefone e indicativo', '+33', '612 345 678', '+33612345678'],
    ['número internacional', '+351', '+34 612 345 678', '+34612345678'],
  ])('atualiza a revisão e o corpo enviado ao corrigir %s', async (_, code, phone, expected) => {
    await review();
    expect(text()).toContain('+351912345678');
    click('Corrigir os meus dados');
    selectCountry(code);
    fill('phone', phone);
    click('Rever o meu pedido');
    await settle();
    const reviewedPhone = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('dl > div'),
    )
      .find((row) => row.querySelector('dt')?.textContent === 'Telemóvel para confirmação')
      ?.querySelector('dd')?.textContent;
    submitBooking();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'portal-csrf' });
    await settle();
    const req = http.expectOne('/api/patient-portal/session/gabinete/requests');
    req.flush(receipt);
    await settle();
    expect(req.request.body.phone).toBe(expected);
    expect(reviewedPhone).toBe(expected);
  });
  it('impede o envio nativo do formulário de revisão', async () => {
    await review();
    const event = submitBooking();
    expect(event.defaultPrevented).toBe(true);
  });

  it('produz um único pedido quando o clique no botão e o submit do formulário coincidem', async () => {
    await review();
    const http = TestBed.inject(HttpTestingController);
    const button = buttons().find((b) =>
      b.textContent?.includes('Enviar pedido de marcação'),
    ) as HTMLButtonElement;
    button.click();
    submitBooking();
    http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'portal-csrf' });
    await settle();
    const requests = http.match((req) => req.method === 'POST' && req.url.endsWith('/requests'));
    expect(requests).toHaveLength(1);
    requests[0].flush(receipt);
    await settle();
  });

  it('volta a pedir consentimento ao fazer outra marcação', async () => {
    await review();
    const http = TestBed.inject(HttpTestingController);
    submitBooking();
    http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'portal-csrf' });
    await settle();
    http.expectOne('/api/patient-portal/session/gabinete/requests').flush(receipt);
    await settle();

    click('Fazer outra marcação');
    await settle();
    expect(fixture.componentInstance['form'].controls.consent.value).toBe(false);

    // The session is still valid, so the second booking reaches the review step directly.
    click('Avaliação');
    await settle();
    click('09:00');
    click('Continuar');
    await settle();
    const checkbox = fixture.nativeElement.querySelector(
      'input[type="checkbox"]',
    ) as HTMLInputElement;
    expect(checkbox.checked).toBe(false);
    const submit = buttons().find((b) =>
      b.textContent?.includes('Enviar pedido de marcação'),
    ) as HTMLButtonElement;
    expect(submit.disabled).toBe(true);
  });

  it('atualiza o exemplo do telemóvel ao mudar o indicativo e ao voltar aos dados', async () => {
    await review();
    click('Corrigir os meus dados');
    const phone = () =>
      fixture.nativeElement.querySelector('[formcontrolname="phone"]') as HTMLInputElement;
    expect(phone().placeholder).toBe('912 345 678');
    selectCountry('+34');
    expect(phone().placeholder).toBe('612 345 678');
    selectCountry('+33');
    expect(phone().placeholder).toBe('6 12 34 56 78');
    click('Rever o meu pedido');
    await settle();
    click('Corrigir os meus dados');
    expect(phone().placeholder).toBe('6 12 34 56 78');
    selectCountry('+351');
    expect(phone().placeholder).toBe('912 345 678');
  });
  it('apresenta profissionais distintos à mesma hora e envia o escolhido', async () => {
    api.slots.mockReturnValue(
      of([slot, { ...slot, practitionerId: 'rui', practitionerName: 'Rui' }]),
    );
    click('Avaliação');
    await settle();
    const choices = buttons().filter((b) => b.textContent?.includes('09:00'));
    expect(choices).toHaveLength(2);
    expect(choices[0].textContent).toContain('Ana');
    expect(choices[1].textContent).toContain('Rui');
    choices[1].click();
    fixture.detectChanges();
    await settle();
    expect(choices[1].getAttribute('aria-pressed')).toBe('true');
    expect(choices[0].getAttribute('aria-pressed')).toBe('false');
    TestBed.inject(HttpTestingController).expectNone('/api/patient-portal/session/gabinete');
    click('Continuar');
    await settle();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/patient-portal/session/gabinete')
      .flush({ token: 'portal-csrf' });
    await settle();
    expect(fixture.nativeElement.querySelector('aside').textContent).toContain('Com Rui');
  });
  it('mostra cada vaga uma única vez na grelha por período, usando uma só leitura', async () => {
    api.slots.mockReturnValue(
      of([{ ...slot, startsAt: '2026-11-01T12:00:00Z', endsAt: '2026-11-01T12:30:00Z' }, slot]),
    );
    click('Avaliação');
    await settle();
    const slotButtons = buttons().filter((b) =>
      /\d{2}:\d{2}–\d{2}:\d{2}/.test(b.textContent ?? ''),
    );
    expect(slotButtons).toHaveLength(2);
    expect(fixture.nativeElement.querySelector('gf-public-availability')).toBeNull();
    expect(api.slots).toHaveBeenCalledTimes(1);
    slotButtons.find((b) => b.textContent?.includes('09:00'))!.click();
    await settle();
    click('Continuar');
    await settle();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/patient-portal/session/gabinete')
      .flush({ token: 'portal-csrf' });
    await settle();
    expect(fixture.nativeElement.querySelector('aside').textContent).toContain('Com Ana');
    expect(api.request).not.toHaveBeenCalled();
  });
  it('não anuncia falta de vagas durante a carga e mostra erro recuperável', async () => {
    const pending = new Subject<PublicSlot[]>();
    api.slots.mockReturnValue(pending);
    click('Avaliação');
    expect(text()).toContain('A procurar horários livres');
    expect(fixture.nativeElement.querySelector('gf-skeleton')).not.toBeNull();
    expect(text()).not.toContain('Sem horários livres neste dia');
    pending.error(new HttpErrorResponse({ status: 503 }));
    await settle();
    expect(fixture.nativeElement.querySelector('gf-alert')?.textContent).toBeTruthy();
    expect(text()).not.toContain('Sem horários livres neste dia');
    api.slots.mockReturnValue(of([slot]));
    click('Tentar carregar horários novamente');
    await settle();
    expect(text()).toContain('09:00');
  });
  it('atualiza os horários sem repetir pedidos de marcação', async () => {
    click('Avaliação');
    await settle();
    buttons()
      .find((button) => button.getAttribute('aria-pressed') === 'true')!
      .click();
    await settle();
    expect(api.slots).toHaveBeenCalledTimes(1);
    expect(text()).toContain('09:00');
    api.slots.mockReturnValue(of([]));
    click('Atualizar horários');
    await settle();
    expect(api.slots).toHaveBeenCalledTimes(2);
    expect(text()).toContain('Sem horários livres neste dia');
    expect(api.request).not.toHaveBeenCalled();
  });
  it('foca o título com o texto da nova etapa', async () => {
    const heading = fixture.nativeElement.querySelector('#step-title') as HTMLHeadingElement;
    const focused: string[] = [];
    vi.spyOn(heading, 'focus').mockImplementation(() => focused.push(heading.textContent!.trim()));
    click('Avaliação');
    await settle();
    expect(focused).toEqual(['Horário']);
  });
  it('cancela a pesquisa antiga e não mostra horários de outro profissional', async () => {
    const old = new Subject<PublicSlot[]>();
    const current = new Subject<PublicSlot[]>();
    api.slots.mockReturnValueOnce(old).mockReturnValueOnce(current);
    click('Avaliação');
    const select = fixture.nativeElement.querySelector('select') as HTMLSelectElement;
    select.value = 'rui';
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(old.observed).toBe(false);
    current.next([{ ...slot, practitionerId: 'rui', practitionerName: 'Rui' }]);
    await settle();
    old.next([slot]);
    await settle();
    const choices = buttons().filter((b) => b.textContent?.includes('09:00'));
    expect(choices).toHaveLength(1);
    expect(choices[0].textContent).toContain('Rui');
  });
  it('limita cada procura a sete dias e permite continuar sem disparos recursivos', async () => {
    api.slots.mockReturnValue(of([]));
    click('Avaliação');
    await settle();
    api.slots.mockClear();
    click('Procurar disponibilidade');
    await settle();
    expect(api.slots).toHaveBeenCalledTimes(7);
    expect(api.slots.mock.calls[0][2]).toBe(addDays(today('Europe/Lisbon'), 1));
    expect(text()).toContain('Sem vagas nos dias pesquisados');
  });
  it('anuncia o avanço da procura na mesma região de estado enquanto mostra o esqueleto', async () => {
    api.slots.mockReturnValue(of([]));
    click('Avaliação');
    await settle();
    const root = fixture.nativeElement as HTMLElement;
    const status = root.querySelector('[role="status"][aria-atomic="true"]')!;
    const first = new Subject<PublicSlot[]>();
    const second = new Subject<PublicSlot[]>();
    api.slots.mockReturnValueOnce(first).mockReturnValueOnce(second);

    click('Procurar disponibilidade');
    expect(status.textContent).toContain('Dia 1 de 7');
    expect(root.querySelector('gf-skeleton')).not.toBeNull();
    first.next([]);
    await settle();
    expect(status.textContent).toContain('Dia 2 de 7');
    second.next([slot]);
    await settle();
    expect(status.textContent).toContain('Encontrámos horários');
    expect(root.querySelector('gf-skeleton')).toBeNull();
  });
  it('pára na primeira vaga e pára perante rate limiting, sem simular falta de vagas', async () => {
    api.slots.mockReturnValue(of([]));
    click('Avaliação');
    await settle();
    api.slots
      .mockClear()
      .mockReturnValueOnce(of([]))
      .mockReturnValueOnce(of([slot]));
    click('Procurar disponibilidade');
    await settle();
    expect(api.slots).toHaveBeenCalledTimes(2);
    api.slots.mockClear().mockReturnValue(throwError(() => new HttpErrorResponse({ status: 429 })));
    click('Procurar disponibilidade');
    await settle();
    expect(api.slots).toHaveBeenCalledTimes(1);
    expect(text()).toContain('Demasiadas tentativas');
    expect(text()).not.toContain('Sem horários livres neste dia');
  });
  it.each([0, 504, 201])(
    'recupera o mesmo pedido quando falta um comprovativo válido (%s)',
    async (status) => {
      await review();
      const http = TestBed.inject(HttpTestingController);
      submitBooking();
      http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'portal-csrf' });
      await settle();
      const first = http.expectOne('/api/patient-portal/session/gabinete/requests');
      const consent = (fixture.nativeElement as HTMLElement).querySelector<HTMLInputElement>(
        'input[type="checkbox"]',
      )!;
      expect(consent.disabled).toBe(true);
      consent.click();
      expect(consent.checked).toBe(true);
      if (status === 0) first.error(new ProgressEvent('error'));
      else if (status === 504) first.flush(null, { status, statusText: 'Gateway Timeout' });
      else first.flush({ reference: 'incompleta' }, { status, statusText: 'Created' });
      await settle();
      http.verify();
      expect(text()).toContain('O gabinete pode ter recebido o pedido');
      expect(document.activeElement).toBe(
        fixture.nativeElement.querySelector('#booking-recovery-title'),
      );
      expect(
        fixture.nativeElement.querySelector('nav[aria-label="Etapas da marcação"]'),
      ).toBeNull();
      expect(
        fixture.nativeElement.querySelector('a[href="/marcar/gabinete/conta"]'),
      ).not.toBeNull();

      click('Tentar o mesmo pedido');
      http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'portal-csrf' });
      await settle();
      const second = http.expectOne('/api/patient-portal/session/gabinete/requests');
      expect(second.request.headers.get('Idempotency-Key')).toBe(
        first.request.headers.get('Idempotency-Key'),
      );
      expect(second.request.body).toEqual(first.request.body);
      second.flush(receipt);
      await settle();
      expect(text()).toContain(receipt.reference);
    },
  );

  it.each([409, 429])('mantém a recuperação após a tentativa receber %s', async (status) => {
    await review();
    const http = TestBed.inject(HttpTestingController);
    submitBooking();
    http.expectOne(portalSession).flush({ token: 'portal-csrf' });
    await settle();
    const first = http.expectOne(portalSession + '/requests');
    first.flush(null, { status: 504, statusText: 'Gateway Timeout' });
    await settle();

    click('Tentar o mesmo pedido');
    http.expectOne(portalSession).flush({ token: 'portal-csrf' });
    await settle();
    const retry = http.expectOne(portalSession + '/requests');
    expect(retry.request.headers.get('Idempotency-Key')).toBe(
      first.request.headers.get('Idempotency-Key'),
    );
    retry.flush(
      { code: 'DomainRule', title: 'Esse horário acabou de ser ocupado.' },
      { status, statusText: status === 409 ? 'Conflict' : 'Too Many Requests' },
    );
    await settle();
    expect(document.activeElement?.textContent).toContain(
      status === 409 ? 'Esse horário acabou de ser ocupado.' : 'Aguarde antes de tentar novamente',
    );
    expect(buttons().some((button) => button.textContent?.includes('Tentar o mesmo pedido'))).toBe(
      status === 429,
    );

    if (status === 409) {
      const anotherSlot = {
        ...slot,
        startsAt: '2026-11-01T10:00:00Z',
        endsAt: '2026-11-01T10:30:00Z',
      };
      api.slots.mockReturnValueOnce(of([anotherSlot]));
      click('Escolher outro horário');
      await settle();
      expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain('Horário');
      expect(fixture.nativeElement.querySelector('.booking-slot[aria-pressed="true"]')).toBeNull();
      click('10:00');
      click('Continuar');
      await settle();
      const consent = (fixture.nativeElement as HTMLElement).querySelector<HTMLInputElement>(
        'input[type="checkbox"]',
      )!;
      expect(consent.checked).toBe(false);
      submitBooking();
      http.expectNone(portalSession + '/requests');
      consent.click();
      fixture.detectChanges();
      submitBooking();
      http.expectOne(portalSession).flush({ token: 'portal-csrf' });
      await settle();
      const newRequest = http.expectOne(portalSession + '/requests');
      expect(newRequest.request.headers.get('Idempotency-Key')).not.toBe(
        first.request.headers.get('Idempotency-Key'),
      );
      newRequest.flush({ ...receipt, ...anotherSlot });
      await settle();
    }
    http.verify();
  });

  it.each(['gabinete', 'GABINETE'])(
    'reabre a recuperação em %s quando a página é destruída antes de o POST responder',
    async (slug) => {
      await review();
      const http = TestBed.inject(HttpTestingController);
      submitBooking();
      http.expectOne(portalSession).flush({ token: 'portal-csrf' });
      await settle();
      http.expectOne(portalSession + '/requests');
      fixture.destroy();

      api.page.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 404 })));
      fixture = TestBed.createComponent(PublicBooking);
      fixture.componentRef.setInput('slug', slug);
      fixture.detectChanges();
      await settle();

      const root = fixture.nativeElement as HTMLElement;
      expect(root.querySelector('#booking-recovery-title')?.textContent?.trim()).toBe(
        'Falta verificar o pedido',
      );
      expect(root.querySelector('form')).toBeNull();
      expect(root.querySelector(`a[href="/marcar/${slug}/conta"]`)).not.toBeNull();
      http.expectNone(portalSession + '/requests');
      window.dispatchEvent(
        new StorageEvent('storage', {
          key: 'gabineteflow.patient-portal-session-event',
          newValue: JSON.stringify({
            id: crypto.randomUUID(),
            senderId: 'other-tab',
            type: 'logout',
          }),
        }),
      );
      await settle();
      expect(root.querySelector('#booking-recovery-title')?.textContent?.trim()).toBe(
        'A sessão mudou',
      );
      expect(root.querySelector(`a[href="/marcar/${slug}/conta"]`)).not.toBeNull();
      click('Iniciar um pedido novo');
      await settle();
      expect(text()).toContain('Página não encontrada');
    },
  );

  it('um catálogo atrasado ao iniciar outro pedido não volta a abrir o passo inicial de outro gabinete', async () => {
    await review();
    const http = TestBed.inject(HttpTestingController);
    submitBooking();
    http.expectOne(portalSession).flush({ token: 'portal-csrf' });
    await settle();
    http.expectOne(portalSession + '/requests');
    fixture.destroy();

    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.detectChanges();
    await settle();

    const catalog = api.page.mock.results[0].value;
    const delayed = new Subject();
    api.page.mockReturnValueOnce(delayed).mockReturnValueOnce(catalog);
    click('Iniciar um pedido novo');
    fixture.componentRef.setInput('slug', 'outro');
    fixture.componentRef.setInput('servico', 'service');
    fixture.detectChanges();
    await settle();
    expect(text()).toContain('Com quem prefere marcar?');

    catalog.subscribe((value: unknown) => delayed.next(value));
    await settle();
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent?.trim()).toBe('Horário');
  });

  it('encaminha para os pedidos quando a sessão muda durante o envio', async () => {
    await review();
    const http = TestBed.inject(HttpTestingController);
    submitBooking();
    http.expectOne(portalSession).flush({ token: 'portal-csrf' });
    await settle();
    const pending = http.expectOne(portalSession + '/requests');

    window.dispatchEvent(
      new StorageEvent('storage', {
        key: 'gabineteflow.patient-portal-session-event',
        newValue: JSON.stringify({
          id: crypto.randomUUID(),
          senderId: 'other-tab',
          type: 'changed',
        }),
      }),
    );
    await settle();
    pending.flush(receipt);
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('#booking-recovery-title')?.textContent).toContain('A sessão mudou');
    expect(root.textContent).not.toContain(receipt.reference);
    expect(root.querySelector('a[href="/marcar/gabinete/conta"]')).not.toBeNull();
    expect(root.querySelector('form')).toBeNull();
  });
  it.each([true, false])(
    'repete uma única vez com o token renovado após CsrfInvalid (segunda tentativa aceite: %s)',
    async (accepted) => {
      await review();
      const http = TestBed.inject(HttpTestingController);
      const session = '/api/patient-portal/session/gabinete';
      const csrfError = { code: 'CsrfInvalid', title: 'Pedido inválido.' };
      const badRequest = { status: 400, statusText: 'Bad Request' };

      submitBooking();
      http.expectOne(session).flush({ token: 'stale-csrf' });
      await settle();
      const first = http.expectOne(session + '/requests');
      expect(first.request.headers.get('X-CSRF-TOKEN')).toBe('stale-csrf');
      first.flush(csrfError, badRequest);
      await settle();

      http.expectOne(session).flush({ token: 'renewed-csrf' });
      await settle();
      const retry = http.expectOne(session + '/requests');
      expect(retry.request.headers.get('X-CSRF-TOKEN')).toBe('renewed-csrf');
      expect(retry.request.headers.get('Idempotency-Key')).toBe(
        first.request.headers.get('Idempotency-Key'),
      );
      expect(retry.request.body).toEqual(first.request.body);

      if (accepted) retry.flush(receipt);
      else retry.flush(csrfError, badRequest);
      await settle();
      http.verify();
      expect(text()).toContain(accepted ? receipt.reference : 'Verifique os dados do pedido');
    },
  );
  it.each([
    [400, 'Verifique os dados do pedido'],
    [429, 'Demasiadas tentativas'],
  ])('apresenta e foca o erro HTTP %s sem repetir o envio', async (status, message) => {
    await review();
    const http = TestBed.inject(HttpTestingController);
    const session = '/api/patient-portal/session/gabinete';
    submitBooking();
    http.expectOne(session).flush({ token: 'portal-csrf' });
    await settle();
    http
      .expectOne(session + '/requests')
      .flush({ code: 'OtherError' }, { status, statusText: 'Error' });
    await settle();
    http.verify();
    const alert = fixture.nativeElement.querySelector('gf-alert:has([role="alert"])');
    expect(alert?.textContent).toContain(message);
    expect(document.activeElement).toBe(alert);
  });
  it('bloqueia cliques repetidos enquanto envia', async () => {
    await review();
    const http = TestBed.inject(HttpTestingController);
    submitBooking();
    http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'portal-csrf' });
    await settle();
    const req = http.expectOne('/api/patient-portal/session/gabinete/requests');
    submitBooking();
    http.expectNone('/api/patient-portal/session/gabinete/requests');
    req.flush(receipt);
    await settle();
  });
  it('volta aos horários no conflito e conserva os dados para a nova escolha', async () => {
    await review();
    const http = TestBed.inject(HttpTestingController);
    submitBooking();
    http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'portal-csrf' });
    await settle();
    http
      .expectOne('/api/patient-portal/session/gabinete/requests')
      .flush(
        { code: 'BookingSlotTaken', title: 'Esse horário acabou de ser ocupado.' },
        { status: 409, statusText: 'Conflict' },
      );
    await settle();
    expect(text()).toContain('Esse horário acabou de ser ocupado');
    expect(fixture.nativeElement.querySelector('aside').textContent).not.toContain('Com Ana');
    click('09:00');
    click('Continuar');
    await settle();
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain(
      'Rever pedido',
    );
    expect(text()).toContain('Maria Silva');
  });
  it('não avança com dados inválidos, foca o primeiro campo inválido e só pede consentimento na revisão', async () => {
    await openIdentification(true);
    fixture.nativeElement
      .querySelector('form')
      .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle();
    expect(text()).toContain('Verifique o número');
    expect(text()).toContain('Indique o nome completo');
    expect(text()).not.toContain('É necessário autorizar');
    expect(text()).not.toContain('Autorize o contacto');
    expect(document.activeElement).toBe(
      fixture.nativeElement.querySelector('[formcontrolname="name"]'),
    );
    expect(api.request).not.toHaveBeenCalled();
  });

  it('pré-seleciona o serviço indicado em ?servico quando existe na lista pública', async () => {
    fixture.destroy();
    api.slots.mockClear();
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.componentRef.setInput('servico', 'service');
    fixture.detectChanges();
    await settle();
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain('Horário');
    expect(fixture.nativeElement.querySelector('aside')?.textContent).toContain('Avaliação');
    expect(fixture.nativeElement.querySelector('#step-title + div')?.textContent).toContain(
      'Avaliação',
    );
    expect(api.slots).toHaveBeenCalledTimes(1);
    expect(api.slots).toHaveBeenCalledWith('gabinete', 'service', expect.any(String), null);
  });

  it('ignora silenciosamente ?servico quando o identificador não existe na lista pública', async () => {
    fixture.destroy();
    api.slots.mockClear();
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.componentRef.setInput('servico', 'servico-inexistente');
    fixture.detectChanges();
    await settle();
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain('Serviço');
    expect(api.slots).not.toHaveBeenCalled();
  });

  it('pré-seleciona ?profissional válido, combina com ?servico, ignora inválido e liga a /g/:slug', async () => {
    const backLink = fixture.nativeElement.querySelector('gf-public-header a[gfButton]');
    expect(backLink?.textContent).toContain('Página inicial');

    // ?profissional alone keeps Step 0 without fetching slots, then filters slots when service is chosen.
    fixture.destroy();
    api.slots.mockClear();
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.componentRef.setInput('profissional', 'rui');
    fixture.detectChanges();
    await settle();
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain('Serviço');
    expect(fixture.nativeElement.querySelector('aside')?.textContent).not.toContain('Rui');
    expect(fixture.nativeElement.querySelector('#step-title + div')?.textContent).toContain('Rui');
    expect(api.slots).not.toHaveBeenCalled();
    click('Avaliação');
    await settle();
    expect(api.slots).toHaveBeenCalledWith('gabinete', 'service', expect.any(String), 'rui');

    // ?servico + ?profissional combined jumps to Step 1 filtered to rui.
    fixture.destroy();
    sessionStorage.clear();
    api.slots.mockClear();
    api.slots.mockReturnValue(of([{ ...slot, practitionerId: 'rui', practitionerName: 'Rui' }]));
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.componentRef.setInput('servico', 'service');
    fixture.componentRef.setInput('profissional', 'rui');
    fixture.detectChanges();
    await settle();
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain('Horário');
    expect((fixture.nativeElement.querySelector('select') as HTMLSelectElement).value).toBe('rui');
    expect(fixture.nativeElement.querySelector('gf-public-availability')).toBeNull();
    expect(fixture.nativeElement.querySelector('gf-public-avatar')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('aside')?.textContent).not.toContain('Rui');
    const filteredSlot = buttons().find((b) => b.textContent?.includes('09:00'))!;
    expect(filteredSlot.querySelector('.sr-only')?.textContent?.trim()).toBe('Rui');
    expect(fixture.nativeElement.querySelector('section h3')?.textContent?.trim()).toMatch(
      /^\p{Lu}/u,
    );
    expect(api.slots).toHaveBeenCalledWith('gabinete', 'service', expect.any(String), 'rui');

    // Unknown ?profissional is silently ignored.
    fixture.destroy();
    sessionStorage.clear();
    api.slots.mockClear();
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.componentRef.setInput('servico', 'service');
    fixture.componentRef.setInput('profissional', 'nao-existe');
    fixture.detectChanges();
    await settle();
    expect(api.slots).toHaveBeenCalledWith('gabinete', 'service', expect.any(String), null);
  });
  it('permite retirar a preferência antes de escolher o serviço, sem consultar vagas', async () => {
    fixture.destroy();
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.componentRef.setInput('profissional', 'rui');
    fixture.detectChanges();
    await settle();

    click('Ver toda a equipa');
    expect(
      fixture.nativeElement.querySelector('#step-title + div')?.textContent ?? '',
    ).not.toContain('Rui');
    expect(api.slots).not.toHaveBeenCalled();

    click('Avaliação');
    await settle();
    expect(api.slots).toHaveBeenCalledExactlyOnceWith(
      'gabinete',
      'service',
      expect.any(String),
      null,
    );
  });

  it('mostra estado não encontrado quando a página de marcação não existe', async () => {
    fixture.destroy();
    api.page.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'inexistente');
    fixture.detectChanges();
    await settle();

    expect(text()).toContain('Página não encontrada');
    expect(text()).toContain('Ver estabelecimentos');
  });

  it('mostra erro de servidor com tentativa novamente ao carregar a página', async () => {
    fixture.destroy();
    const page = {
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
      intro: null,
      privacyNotice: null,
      minNoticeHours: 0,
      maxDaysAhead: 30,
      services: [{ id: 'service', name: 'Avaliação', durationMinutes: 30 }],
      practitioners: [{ id: 'ana', name: 'Ana' }],
    };
    api.page
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(of(page));
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.detectChanges();
    await settle();

    expect(text()).toContain('Não foi possível carregar a página');
    click('Tentar novamente');
    await settle();

    expect(text()).toContain('Marcação online');
    expect(text()).toContain('Gabinete');
  });

  it('mostra fallback inesperado sem texto técnico quando ocorre um erro imprevisto', async () => {
    TestBed.inject(PublicCrashState).markCrashed();
    fixture.detectChanges();

    expect(text()).toContain('Ocorreu um erro inesperado');
    expect(text()).toContain('Tentar novamente');
    expect(text()).not.toContain('TypeError');
    expect(text()).not.toContain('stack');
    expect(text()).not.toContain('Exception');
  });

  it('foca o comprovativo após envio e só copia a referência por ação explícita', async () => {
    await review();
    const http = TestBed.inject(HttpTestingController);
    const writeText = vi.fn().mockResolvedValue(undefined);
    const originalClipboard = Object.getOwnPropertyDescriptor(navigator, 'clipboard');
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    try {
      submitBooking();
      http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'portal-csrf' });
      await settle();
      http.expectOne('/api/patient-portal/session/gabinete/requests').flush(receipt);
      await settle();
      const heading = fixture.nativeElement.querySelector('#receipt-title') as HTMLElement;
      expect(document.activeElement).toBe(heading);
      click('Copiar referência');
      await settle();
      expect(writeText).toHaveBeenCalledWith('ABC12345');
      expect(text()).toContain('Referência ABC12345 copiada.');
      http.verify();
    } finally {
      if (originalClipboard) Object.defineProperty(navigator, 'clipboard', originalClipboard);
      else Reflect.deleteProperty(navigator, 'clipboard');
    }
  });

  it('bloqueia envio anónimo no passo de identificação e mostra um único CTA para a Área de cliente', async () => {
    click('Avaliação');
    await settle();
    click('09:00');
    click('Continuar');
    await settle();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/patient-portal/session/gabinete')
      .flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();
    expect(text()).toContain('Entre na sua Área de cliente para concluir o pedido');
    const root = fixture.nativeElement as HTMLElement;
    const links = Array.from(root.querySelectorAll('a')).filter((a) =>
      a.textContent?.includes('Continuar para a Área de cliente'),
    );
    expect(links).toHaveLength(1);
    expect(links[0].getAttribute('href')).toContain('/marcar/gabinete/conta');
    expect(links[0].getAttribute('href')).toContain('retomar=');
    expect(text()).toContain('a conta é criada automaticamente');
    expect(text()).not.toContain('Criar conta');
    // Nothing to fill in before signing in: what is typed here would be lost on the way to the email link.
    expect(root.querySelectorAll('[formcontrolname]')).toHaveLength(0);
    expect(text()).not.toContain('Precisamos apenas destes dados');
    expect(root.querySelector('button[type="submit"]')).toBeNull();
    expect(sessionStorage.getItem('gabineteflow.booking-draft.gabinete')).toContain('startsAt');
    TestBed.inject(HttpTestingController).expectNone(portalSession + '/requests');
  });

  it('mostra os contactos da sessão na revisão e permite enviar após aceitar o consentimento', async () => {
    click('Avaliação');
    await settle();
    click('09:00');
    click('Continuar');
    await settle();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/patient-portal/session/gabinete')
      .flush({
        token: 'portal-csrf',
        contact: { name: 'Maria Silva', phone: '+351912345678', email: 'maria@example.test' },
      });
    await settle();
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain(
      'Rever pedido',
    );
    expect(text()).toMatch(/A marcar como\s+Maria Silva/);
    expect(text()).toContain('+351912345678');
    expect(text()).toContain('maria@example.test');
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('input[formcontrolname="name"]')).toBeNull();
    expect(
      root.querySelector(
        'button[aria-label="Terminar sessão"][title="Terminar sessão"] gf-icon[name="logout"]',
      ),
    ).not.toBeNull();
    expect(sessionStorage.getItem('gabineteflow.booking-draft.gabinete')).not.toContain(
      contact.email,
    );
    const submit = buttons().find((b) => b.textContent?.includes('Enviar pedido de marcação'));
    expect(submit?.disabled).toBe(true);
    const consent = fixture.nativeElement.querySelector(
      'input[type="checkbox"]',
    ) as HTMLInputElement;
    expect(consent.checked).toBe(false);
    consent.click();
    fixture.detectChanges();
    expect(
      (
        buttons().find((b) =>
          b.textContent?.includes('Enviar pedido de marcação'),
        ) as HTMLButtonElement
      ).disabled,
    ).toBe(false);
    submitBooking();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne(portalSession).flush({ token: 'renewed-csrf', contact });
    await settle();
    const request = http.expectOne(portalSession + '/requests');
    expect(request.request.headers.get('Idempotency-Key')).toBeTruthy();
    expect(request.request.body).toMatchObject({ ...contact, consent: true });
    request.flush(receipt);
    await settle();
    expect(text()).toContain(receipt.reference);
  });

  it('permite alterar os contactos deste pedido no formulário preenchido', async () => {
    await openIdentification(true, contact);
    click('Alterar dados');
    await settle();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector<HTMLInputElement>('[formcontrolname="name"]')?.value).toBe(
      contact.name,
    );
    expect(root.querySelector<HTMLInputElement>('[formcontrolname="phone"]')?.value).toBe(
      '912345678',
    );
    expect(root.querySelector<HTMLInputElement>('[formcontrolname="email"]')?.value).toBe(
      contact.email,
    );
  });

  // Hidden fields would not prove it: the values themselves must be gone from the form.
  function expectContactErased(root: HTMLElement): void {
    const { name, phone, email, consent } = fixture.componentInstance['form'].getRawValue();
    expect({ name, phone, email, consent }).toEqual({
      name: '',
      phone: '',
      email: '',
      consent: false,
    });
    expect(root.querySelectorAll('[formcontrolname]')).toHaveLength(0);
  }

  it('volta à entrada, sem contactos e com o mesmo serviço e horário quando a sessão expira', async () => {
    await openIdentification(true, contact);
    const root = fixture.nativeElement as HTMLElement;
    root.querySelector<HTMLInputElement>('input[type="checkbox"]')!.click();
    fixture.detectChanges();
    submitBooking();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne(portalSession).flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();
    http.expectNone(portalSession + '/requests');
    expect(text()).toContain('A sessão terminou');
    expect(text()).not.toContain(contact.name);
    expectContactErased(root);
    const summary = root.querySelector('aside');
    expect(summary?.textContent).toContain('Avaliação');
    expect(summary?.textContent).toContain('09:00');
  });

  it('termina a sessão pelo ícone da marcação e mantém a seleção', async () => {
    await openIdentification(true, contact);
    const root = fixture.nativeElement as HTMLElement;
    const logout = root.querySelector<HTMLButtonElement>('button[aria-label="Terminar sessão"]')!;
    logout.click();
    fixture.detectChanges();
    expect(logout.getAttribute('aria-busy')).toBe('true');
    const http = TestBed.inject(HttpTestingController);
    const request = http.expectOne({ method: 'POST', url: '/api/patient-portal/session/logout' });
    expect(request.request.headers.get('X-CSRF-TOKEN')).toBe('portal-csrf');
    request.flush(null, { status: 204, statusText: 'No Content' });
    await settle();
    expect(root.querySelector('button[aria-label="Terminar sessão"]')).toBeNull();
    expectContactErased(root);
    expect(root.querySelector('aside')?.textContent).toContain('09:00');
  });

  it('impede o envio de contactos da conta anterior quando o cookie muda', async () => {
    await openIdentification(true, contact);
    const root = fixture.nativeElement as HTMLElement;
    root.querySelector<HTMLInputElement>('input[type="checkbox"]')!.click();
    fixture.detectChanges();
    submitBooking();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne(portalSession).flush({
      token: 'another-csrf',
      contact: { name: null, phone: null, email: 'outra@example.test' },
    });
    await settle();
    http.verify();
    expectContactErased(root);
    expect(text()).not.toContain(contact.name);
  });

  it.each([
    ['Alterar serviço', 'Serviço'],
    ['Alterar horário', 'Horário'],
  ])('concentra o resumo na revisão e permite voltar com «%s»', async (action, heading) => {
    const root = fixture.nativeElement as HTMLElement;
    const summary = () => root.querySelector('aside[aria-label="Resumo da marcação"]');
    expect(summary()).not.toBeNull();
    click('Avaliação');
    await settle();
    expect(summary()).not.toBeNull();
    click('09:00');
    click('Continuar');
    await settle();
    expect(summary()).not.toBeNull();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/patient-portal/session/gabinete')
      .flush({
        token: 'portal-csrf',
        contact: { name: 'Maria Silva', phone: '+351912345678', email: 'maria@example.test' },
      });
    await settle();
    expect(root.querySelector('#step-title')?.textContent?.trim()).toBe('Rever pedido');
    expect(summary()).toBeNull();
    const review = root.querySelector('section[aria-labelledby="step-title"]')!;
    expect(review.textContent).toContain('Hora de Lisboa');
    expect(review.textContent).not.toContain('Europe/Lisbon');
    const edit = Array.from(review.querySelectorAll('button')).find(
      (button) => button.textContent?.trim() === action,
    );
    expect(edit).toBeDefined();
    edit!.click();
    await settle();
    expect(root.querySelector('#step-title')?.textContent?.trim()).toBe(heading);
    expect(summary()).not.toBeNull();
  });

  it('mantém na identificação quando faltam dados obrigatórios, sem consentimento automático', async () => {
    click('Avaliação');
    await settle();
    click('09:00');
    click('Continuar');
    await settle();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/patient-portal/session/gabinete')
      .flush({ token: 'portal-csrf', contact: { name: 'Maria Silva', phone: null, email: null } });
    await settle();
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain(
      'Os seus dados',
    );
    expect(
      (fixture.nativeElement.querySelector('[formcontrolname="name"]') as HTMLInputElement).value,
    ).toBe('Maria Silva');
    expect(
      (fixture.nativeElement.querySelector('[formcontrolname="phone"]') as HTMLInputElement).value,
    ).toBe('');
  });

  it('em 401 no envio preserva o horário, reautentica e mantém idempotência em retries sem alteração', async () => {
    await review();
    const http = TestBed.inject(HttpTestingController);
    submitBooking();
    http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'stale-csrf' });
    await settle();
    const first = http.expectOne('/api/patient-portal/session/gabinete/requests');
    first.flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();
    // retry once with fresh session
    http
      .expectOne('/api/patient-portal/session/gabinete')
      .flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();
    expect(text()).toContain('A sessão terminou');
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain(
      'Os seus dados',
    );
    expect(fixture.nativeElement.querySelector('aside')?.textContent).toContain('09:00');
  });

  it('distingue falha transitória de sessão de anónimo no envio', async () => {
    await review();
    const http = TestBed.inject(HttpTestingController);
    submitBooking();
    http
      .expectOne('/api/patient-portal/session/gabinete')
      .flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();
    expect(text()).toContain('Não foi possível confirmar a sua sessão neste momento');
    expect(text()).toContain('O pedido não foi enviado');
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain(
      'Rever pedido',
    );
  });

  it('verifica sessão e vagas em paralelo e repete a retoma se a leitura de vagas falhar', async () => {
    fixture.destroy();
    const day = addDays(today('UTC'), 2);
    const startsAt = `${day}T09:00:00Z`;
    const endsAt = `${day}T09:30:00Z`;
    const resumeSlot: PublicSlot = {
      practitionerId: 'ana',
      practitionerName: 'Ana',
      startsAt,
      endsAt,
    };
    const resume = encodeBookingResume({
      serviceId: 'service',
      practitionerId: 'ana',
      visitDate: day,
      selectedStartInstant: startsAt,
    })!;
    api.page.mockReturnValue(
      of({
        clinicName: 'Gabinete',
        timeZone: 'UTC',
        intro: null,
        privacyNotice: null,
        minNoticeHours: 0,
        maxDaysAhead: 3650,
        services: [{ id: 'service', name: 'Avaliação', durationMinutes: 30 }],
        practitioners: [
          { id: 'ana', name: 'Ana' },
          { id: 'rui', name: 'Rui' },
        ],
      }),
    );
    const first = new Subject<PublicSlot[]>();
    const retry = new Subject<PublicSlot[]>();
    api.slots.mockReturnValueOnce(first).mockReturnValueOnce(retry);
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      imports: [PublicBooking],
      providers: [
        provideRouter([
          { path: 'marcar/:slug', children: [] },
          { path: 'marcar/:slug/conta', children: [] },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: OnlineBookingApi, useValue: api },
      ],
    });
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.componentRef.setInput('retomar', resume);
    fixture.detectChanges();
    await settle();
    const http = TestBed.inject(HttpTestingController);
    expect(first.observed).toBe(true);
    http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'portal-csrf' });
    first.error(new HttpErrorResponse({ status: 503 }));
    await settle();
    click('Tentar carregar horários novamente');
    expect(retry.observed).toBe(true);
    http.expectOne('/api/patient-portal/session/gabinete').flush({
      token: 'portal-csrf',
      contact: { name: 'Maria Silva', phone: '+351912345678', email: null },
    });
    await settle();
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain('Horário');
    retry.next([{ ...resumeSlot, startsAt: `${day}T08:00:00Z` }, resumeSlot]);
    await settle();
    expect(api.slots).toHaveBeenNthCalledWith(1, 'gabinete', 'service', day, 'ana');
    expect(api.slots).toHaveBeenNthCalledWith(2, 'gabinete', 'service', day, 'ana');
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain(
      'Rever pedido',
    );
    expect(
      fixture.nativeElement.querySelector('section[aria-labelledby="step-title"]')?.textContent,
    ).toContain('09:00');
  });

  it('guarda só a seleção em sessionStorage, sem dados pessoais, e repõe o estado após um refresh', async () => {
    const draftKey = 'gabineteflow.booking-draft.gabinete';
    await openIdentification(true);
    fill('name', 'Maria Rascunho');
    fill('phone', '912 345 678');
    fill('email', 'maria@example.test');
    await settle();

    const raw = sessionStorage.getItem(draftKey);
    expect(raw).not.toBeNull();
    const saved = JSON.parse(raw!) as Record<string, unknown>;
    expect(saved['step']).toBe(2);
    expect(saved['serviceId']).toBe('service');
    expect(saved['chosen']).toEqual(
      expect.objectContaining({ startsAt: slot.startsAt, practitionerId: 'ana' }),
    );
    expect(saved).not.toHaveProperty('form');
    expect(raw).not.toContain('Maria');
    expect(raw).not.toContain('912');
    expect(raw).not.toContain('maria@example');

    // Simulate a mobile refresh: a new component instance on the same slug.
    fixture.destroy();
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.detectChanges();
    await settle();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/patient-portal/session/gabinete')
      .flush({ token: 'portal-csrf' });
    await settle();

    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain(
      'Os seus dados',
    );
    expect(
      (fixture.nativeElement.querySelector('[formcontrolname="name"]') as HTMLInputElement).value,
    ).toBe('');
    expect(
      (fixture.nativeElement.querySelector('[formcontrolname="phone"]') as HTMLInputElement).value,
    ).toBe('');
    expect(fixture.nativeElement.querySelector('aside')?.textContent).toContain('09:00');
    expect(api.slots).toHaveBeenLastCalledWith('gabinete', 'service', expect.any(String), null);

    // Completing the booking clears the draft.
    fill('name', 'Maria Silva');
    fill('phone', '912 345 678');
    fixture.nativeElement
      .querySelector('form')
      ?.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle();
    (fixture.nativeElement.querySelector('input[type="checkbox"]') as HTMLInputElement).click();
    fixture.detectChanges();
    submitBooking();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'portal-csrf' });
    await settle();
    http.expectOne('/api/patient-portal/session/gabinete/requests').flush(receipt);
    await settle();
    expect(sessionStorage.getItem(draftKey)).toBeNull();
    expect(text()).toContain('ABC12345');
  });

  it('não restaura o rascunho quando ?retomar= aponta para um pedido válido', async () => {
    const draftKey = 'gabineteflow.booking-draft.gabinete';
    sessionStorage.setItem(
      draftKey,
      JSON.stringify({
        step: 3,
        serviceId: 'service',
        practitionerId: null,
        date: today('Europe/Lisbon'),
        chosen: null,
      }),
    );
    const day = addDays(today('UTC'), 2);
    const startsAt = `${day}T09:00:00Z`;
    const resumeSlot: PublicSlot = {
      practitionerId: 'ana',
      practitionerName: 'Ana',
      startsAt,
      endsAt: `${day}T09:30:00Z`,
    };
    api.page.mockReturnValue(
      of({
        clinicName: 'Gabinete',
        timeZone: 'UTC',
        intro: null,
        privacyNotice: null,
        minNoticeHours: 0,
        maxDaysAhead: 3650,
        services: [{ id: 'service', name: 'Avaliação', durationMinutes: 30 }],
        practitioners: [{ id: 'ana', name: 'Ana' }],
      }),
    );
    api.slots.mockReturnValue(of([resumeSlot]));
    const resume = encodeBookingResume({
      serviceId: 'service',
      practitionerId: 'ana',
      visitDate: day,
      selectedStartInstant: startsAt,
    })!;
    fixture.destroy();
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.componentRef.setInput('retomar', resume);
    fixture.detectChanges();
    await settle();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/patient-portal/session/gabinete')
      .flush({
        token: 'portal-csrf',
        contact: { name: 'Maria Silva', phone: '+351912345678', email: null },
      });
    await settle();
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain(
      'Rever pedido',
    );
    expect(text()).toContain('Maria Silva');
    expect(text()).not.toContain('Rascunho Antigo');
  });

  it('foca o título do passo ao retomar um pedido válido', async () => {
    const day = addDays(today('UTC'), 2);
    const startsAt = `${day}T09:00:00Z`;
    const resumeSlot: PublicSlot = {
      practitionerId: 'ana',
      practitionerName: 'Ana',
      startsAt,
      endsAt: `${day}T09:30:00Z`,
    };
    api.page.mockReturnValue(
      of({
        clinicName: 'Gabinete',
        timeZone: 'UTC',
        intro: null,
        privacyNotice: null,
        minNoticeHours: 0,
        maxDaysAhead: 3650,
        services: [{ id: 'service', name: 'Avaliação', durationMinutes: 30 }],
        practitioners: [{ id: 'ana', name: 'Ana' }],
      }),
    );
    api.slots.mockReturnValue(of([resumeSlot]));
    const resume = encodeBookingResume({
      serviceId: 'service',
      practitionerId: 'ana',
      visitDate: day,
      selectedStartInstant: startsAt,
    })!;
    fixture.destroy();
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.componentRef.setInput('retomar', resume);
    fixture.detectChanges();
    await settle();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/patient-portal/session/gabinete')
      .flush({
        token: 'portal-csrf',
        contact: { name: 'Maria Silva', phone: '+351912345678', email: null },
      });
    await settle();
    const heading = fixture.nativeElement.querySelector('#step-title') as HTMLElement;
    expect(heading.textContent).toContain('Rever pedido');
    expect(document.activeElement).toBe(heading);
  });

  it('mantém o cliente no passo do horário quando a vaga retomada já não é oferecida', async () => {
    const day = addDays(today('UTC'), 2);
    const startsAt = `${day}T09:00:00Z`;
    const resumeSlot: PublicSlot = {
      practitionerId: 'ana',
      practitionerName: 'Ana',
      startsAt,
      endsAt: `${day}T09:30:00Z`,
    };
    api.page.mockReturnValue(
      of({
        clinicName: 'Gabinete',
        timeZone: 'UTC',
        intro: null,
        privacyNotice: null,
        minNoticeHours: 0,
        maxDaysAhead: 3650,
        services: [{ id: 'service', name: 'Avaliação', durationMinutes: 30 }],
        practitioners: [{ id: 'ana', name: 'Ana' }],
      }),
    );
    api.slots.mockReturnValue(
      of([{ ...resumeSlot, startsAt: `${day}T10:00:00Z`, endsAt: `${day}T10:30:00Z` }]),
    );
    const resume = encodeBookingResume({
      serviceId: 'service',
      practitionerId: 'ana',
      visitDate: day,
      selectedStartInstant: startsAt,
    })!;
    fixture.destroy();
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.componentRef.setInput('retomar', resume);
    fixture.detectChanges();
    await settle();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/patient-portal/session/gabinete')
      .flush({ token: 'portal-csrf' });
    await settle();

    expect(api.slots).toHaveBeenCalledWith('gabinete', 'service', day, 'ana');
    expect(fixture.componentInstance['step']()).toBe(1);
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain('Horário');
    expect(text()).toContain('O horário que tinha escolhido já não está disponível');
    expect(fixture.componentInstance['chosen']()).toBeNull();
  });

  it('descarta um ?retomar= que aponta para um serviço que já não existe', async () => {
    const day = addDays(today('UTC'), 2);
    const resume = encodeBookingResume({
      serviceId: 'servico-que-saiu',
      practitionerId: 'ana',
      visitDate: day,
      selectedStartInstant: `${day}T09:00:00Z`,
    })!;
    fixture.destroy();
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.componentRef.setInput('retomar', resume);
    fixture.detectChanges();
    await settle();

    const http = TestBed.inject(HttpTestingController);
    http.expectNone('/api/patient-portal/session/gabinete');
    expect(api.slots).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain('Serviço');
    expect(text()).toContain('O pedido anterior já não está disponível');
    expect(sessionStorage.getItem('gabineteflow.booking-draft.gabinete')).toBeNull();
  });

  it('renders seven equal-column day chips across at most two mobile rows and one desktop row without stretching the last chip', async () => {
    api.slots.mockReturnValue(of([]));
    click('Avaliação');
    await settle();
    const strip = (fixture.nativeElement as HTMLElement).querySelector('.booking-day-strip')!;
    expect(strip.classList.contains('grid')).toBe(true);
    expect(strip.classList.contains('grid-cols-4')).toBe(true);
    expect(strip.classList.contains('md:grid-cols-7')).toBe(true);
    expect(strip.classList.contains('overflow-x-auto')).toBe(false);

    const dayButtons = Array.from(strip.querySelectorAll<HTMLButtonElement>('.booking-day'));
    expect(dayButtons).toHaveLength(7);
    for (const chip of dayButtons) {
      expect(chip.classList.contains('grow')).toBe(false);
      expect(chip.classList.contains('min-h-11')).toBe(true);
      expect(chip.hasAttribute('aria-pressed')).toBe(true);
    }
    expect(dayButtons.filter((chip) => chip.getAttribute('aria-pressed') === 'true')).toHaveLength(
      1,
    );
  });

  it('pagina a janela de sete dias a partir do início visível, mesmo com um dia escolhido a meio', async () => {
    api.slots.mockReturnValue(of([]));
    click('Avaliação');
    await settle();
    const next = dayArrow('Semana seguinte');
    const previous = dayArrow('Semana anterior');
    const first = api.slots.mock.calls.at(-1)![2] as string;
    expect(previous.disabled).toBe(true);
    expect(next.disabled).toBe(false);

    // A mid-window day must not shift the paging base: the window moves by 7 from windowStart.
    const chips = () => buttons().filter((b) => b.classList.contains('booking-day'));
    chips()[3].click();
    fixture.detectChanges();
    await settle();
    expect(api.slots.mock.calls.at(-1)![2]).toBe(addDays(first, 3));

    next.click();
    fixture.detectChanges();
    await settle();
    expect(fixture.componentInstance['windowStart']()).toBe(addDays(first, 7));
    expect(fixture.componentInstance['days']()[0]).toBe(addDays(first, 7));
    expect(api.slots.mock.calls.at(-1)![2]).toBe(addDays(first, 7));

    previous.click();
    fixture.detectChanges();
    await settle();
    expect(fixture.componentInstance['windowStart']()).toBe(first);
    // The selected day sat outside the restored window, so it clamps to the nearest edge.
    expect(api.slots.mock.calls.at(-1)![2]).toBe(addDays(first, 6));
  });

  it('mantém sete dias na última janela e desativa «seguinte» no fim do período', async () => {
    api.slots.mockReturnValue(of([]));
    click('Avaliação');
    await settle();
    const next = dayArrow('Semana seguinte');
    const last = fixture.componentInstance['lastDay']() as string;
    const lastStart = fixture.componentInstance['lastWindowStart']() as string;
    expect(lastStart).toBe(addDays(last, -6));

    // Keep date inside the window, as chooseDate/syncDayWindow always do.
    const nearEnd = addDays(last, -8);
    fixture.componentInstance['windowStart'].set(nearEnd);
    fixture.componentInstance['date'].set(nearEnd);
    fixture.detectChanges();
    next.click();
    fixture.detectChanges();
    await settle();
    expect(fixture.componentInstance['windowStart']()).toBe(lastStart);
    expect(fixture.componentInstance['days']()).toHaveLength(7);
    expect(api.slots.mock.calls.at(-1)![2]).toBe(lastStart);
    expect(next.disabled).toBe(true);
  });

  it('mostra a vaga uma única vez na grelha quando o profissional vem pré-escolhido', async () => {
    fixture.destroy();
    sessionStorage.clear();
    api.page.mockReturnValue(
      of({
        clinicName: 'Gabinete',
        timeZone: 'Europe/Lisbon',
        intro: null,
        privacyNotice: null,
        minNoticeHours: 0,
        maxDaysAhead: 30,
        services: [{ id: 'service', name: 'Avaliação', durationMinutes: 30, equipmentId: 'eq1' }],
        practitioners: [{ id: 'ana', name: 'Ana' }],
        equipment: [{ id: 'eq1', name: 'Máquina de testes' }],
      }),
    );
    api.slots.mockReturnValue(of([{ ...slot, equipmentId: 'eq1' }]));
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.componentRef.setInput('servico', 'service');
    fixture.componentRef.setInput('profissional', 'ana');
    fixture.detectChanges();
    await settle();

    expect(fixture.nativeElement.querySelector('gf-public-availability')).toBeNull();
    const slotButtons = buttons().filter((b) =>
      /\d{2}:\d{2}–\d{2}:\d{2}/.test(b.textContent ?? ''),
    );
    expect(slotButtons).toHaveLength(1);
    expect(slotButtons[0].textContent).toContain('09:00');
  });

  it('mostra um esqueleto editorial enquanto carrega a página de marcação', async () => {
    fixture.destroy();
    api.page.mockReturnValue(new Subject());
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.detectChanges();
    await settle();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('gf-skeleton')).not.toBeNull();
    const status = root.querySelector('[role="status"]');
    expect(status?.textContent).toContain('A carregar página de marcação.');
    expect(status?.classList.contains('sr-only')).toBe(true);
    expect(root.querySelector('[aria-hidden="true"] gf-skeleton')).not.toBeNull();
  });

  it('define o título do documento com o nome do gabinete', () => {
    expect(TestBed.inject(Title).getTitle()).toBe('Marcar · Gabinete');
  });

  it('reinicia o estado em memória quando o gabinete muda na mesma rota', async () => {
    click('Avaliação');
    await settle();
    expect(fixture.componentInstance['serviceId']()).toBe('service');
    expect(sessionStorage.getItem('gabineteflow.booking-draft.gabinete')).not.toBeNull();

    api.page.mockImplementation(() =>
      of({
        clinicName: 'Outro gabinete',
        timeZone: 'Europe/Lisbon',
        intro: null,
        privacyNotice: null,
        minNoticeHours: 0,
        maxDaysAhead: 30,
        services: [{ id: 'service', name: 'Avaliação', durationMinutes: 30 }],
        practitioners: [{ id: 'ana', name: 'Ana' }],
      }),
    );
    fixture.componentRef.setInput('slug', 'outro');
    fixture.detectChanges();
    await settle();

    expect(api.page).toHaveBeenLastCalledWith('outro');
    expect(fixture.componentInstance['step']()).toBe(0);
    expect(fixture.componentInstance['serviceId']()).toBeNull();
    expect(fixture.componentInstance['practitionerId']()).toBeNull();
    expect(fixture.componentInstance['chosen']()).toBeNull();
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain('Serviço');
    expect(sessionStorage.getItem('gabineteflow.booking-draft.gabinete')).toBeNull();
    expect(sessionStorage.getItem('gabineteflow.booking-draft.outro')).toBeNull();
  });

  it('descarta o rascunho quando a data guardada não existe no calendário', async () => {
    const draftKey = 'gabineteflow.booking-draft.gabinete';
    sessionStorage.setItem(
      draftKey,
      JSON.stringify({
        step: 1,
        serviceId: 'service',
        practitionerId: null,
        date: '2026-11-31',
        chosen: null,
      }),
    );
    fixture.destroy();
    api.slots.mockClear();
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.detectChanges();
    await settle();

    expect(sessionStorage.getItem(draftKey)).toBeNull();
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain('Serviço');
    expect(api.slots).not.toHaveBeenCalled();
  });

  it('conserva a vaga guardada quando a leitura de horários falha e recupera-a na nova tentativa', async () => {
    const draftKey = 'gabineteflow.booking-draft.gabinete';
    const day = today('Europe/Lisbon');
    const draftSlot: PublicSlot = {
      practitionerId: 'ana',
      practitionerName: 'Ana',
      startsAt: `${day}T09:00:00Z`,
      endsAt: `${day}T09:30:00Z`,
    };
    api.slots.mockReturnValue(of([draftSlot]));
    api.slots.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })));
    sessionStorage.setItem(
      draftKey,
      JSON.stringify({
        step: 2,
        serviceId: 'service',
        practitionerId: null,
        date: day,
        chosen: draftSlot,
      }),
    );
    fixture.destroy();
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.detectChanges();
    await settle();

    expect(fixture.componentInstance['step']()).toBe(1);
    expect(fixture.componentInstance['chosen']()?.startsAt).toBe(draftSlot.startsAt);
    const saved = JSON.parse(sessionStorage.getItem(draftKey) ?? 'null') as {
      chosen: { startsAt: string } | null;
    } | null;
    expect(saved?.chosen?.startsAt).toBe(draftSlot.startsAt);

    click('Tentar carregar horários novamente');
    await settle();

    expect(fixture.componentInstance['chosen']()?.startsAt).toBe(draftSlot.startsAt);
    const retried = JSON.parse(sessionStorage.getItem(draftKey) ?? 'null') as {
      chosen: { startsAt: string } | null;
    } | null;
    expect(retried?.chosen?.startsAt).toBe(draftSlot.startsAt);
  });

  it('apaga o rascunho de marcação quando o portal termina a sessão noutro separador', async () => {
    const draftKey = 'gabineteflow.booking-draft.gabinete';
    click('Avaliação');
    await settle();
    expect(sessionStorage.getItem(draftKey)).not.toBeNull();

    window.dispatchEvent(
      new StorageEvent('storage', {
        key: 'gabineteflow.patient-portal-session-event',
        newValue: JSON.stringify({
          id: crypto.randomUUID(),
          senderId: 'other-tab',
          type: 'logout',
        }),
      }),
    );
    await settle();

    expect(sessionStorage.getItem(draftKey)).toBeNull();
  });

  it('resume a etapa atual e mantém o nome acessível de cada passo', () => {
    const nav = (fixture.nativeElement as HTMLElement).querySelector(
      'nav[aria-label="Etapas da marcação"]',
    )!;
    expect(nav.textContent).toContain('Passo 1 de 4 · Serviço');
    const steps = Array.from(nav.querySelectorAll('button'));
    expect(steps).toHaveLength(4);
    const names = ['Serviço', 'Horário', 'Os seus dados', 'Rever pedido'];
    steps.forEach((step, index) => expect(step.textContent).toContain(names[index]));
    expect(steps[0].getAttribute('aria-current')).toBe('step');
    expect(steps[1].getAttribute('aria-current')).toBeNull();
  });

  it('repõe o título dinâmico do gabinete depois de limpar o ?retomar= do URL', async () => {
    fixture.destroy();
    const day = addDays(today('UTC'), 2);
    const startsAt = `${day}T09:00:00Z`;
    const resumeSlot: PublicSlot = {
      practitionerId: 'ana',
      practitionerName: 'Ana',
      startsAt,
      endsAt: `${day}T09:30:00Z`,
    };
    api.page.mockReturnValue(
      of({
        clinicName: 'Gabinete',
        timeZone: 'UTC',
        intro: null,
        privacyNotice: null,
        minNoticeHours: 0,
        maxDaysAhead: 3650,
        services: [{ id: 'service', name: 'Avaliação', durationMinutes: 30 }],
        practitioners: [{ id: 'ana', name: 'Ana' }],
      }),
    );
    const slots = new Subject<PublicSlot[]>();
    api.slots.mockReturnValue(slots);
    const resume = encodeBookingResume({
      serviceId: 'service',
      practitionerId: 'ana',
      visitDate: day,
      selectedStartInstant: startsAt,
    })!;
    const title = TestBed.inject(Title);
    const setTitle = vi.spyOn(title, 'setTitle');
    const router = TestBed.inject(Router);
    const navigate = vi.spyOn(router, 'navigate').mockResolvedValue(true);
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.componentRef.setInput('retomar', resume);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));

    // The page effect already applied the clinic title before the resume completes.
    fixture.detectChanges();
    expect(setTitle).toHaveBeenCalledWith('Marcar · Gabinete');

    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'portal-csrf' });
    slots.next([resumeSlot]);
    await settle();

    expect(navigate).toHaveBeenCalled();
    expect(setTitle).toHaveBeenLastCalledWith('Marcar · Gabinete');
    expect(setTitle.mock.invocationCallOrder.at(-1)!).toBeGreaterThan(
      navigate.mock.invocationCallOrder[0],
    );
  });

  it('mantém a janela de sete dias estável ao escolher um dia visível', async () => {
    api.slots.mockReturnValue(of([]));
    click('Avaliação');
    await settle();
    const dayLabels = () =>
      Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('.booking-day')).map((b) =>
        b.textContent?.trim(),
      );
    const before = dayLabels();
    expect(before.length).toBeGreaterThan(1);
    const third = buttons().filter((b) => b.classList.contains('booking-day'))[2];
    third.click();
    fixture.detectChanges();
    await settle();
    expect(dayLabels()).toEqual(before);
  });

  it('descarta a resposta de um pedido enviado antes de mudar de gabinete', async () => {
    await review();
    const http = TestBed.inject(HttpTestingController);
    submitBooking();
    http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'portal-csrf' });
    await settle();
    const pending = http.expectOne('/api/patient-portal/session/gabinete/requests');
    // The clinic changes while the POST is still in flight.
    fixture.componentRef.setInput('slug', 'outro');
    fixture.detectChanges();
    await settle();
    pending.flush(receipt);
    await settle();
    expect(text()).not.toContain('ABC12345');
    expect(text()).not.toContain('O seu pedido foi recebido');
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain('Serviço');
  });

  it('oferece limpar a pesquisa quando nenhum serviço corresponde', async () => {
    fixture.destroy();
    api.page.mockReturnValue(
      of({
        clinicName: 'Gabinete',
        timeZone: 'Europe/Lisbon',
        intro: null,
        privacyNotice: null,
        minNoticeHours: 0,
        maxDaysAhead: 30,
        services: Array.from({ length: 6 }, (_, i) => ({
          id: `s${i}`,
          name: `Serviço ${i}`,
          durationMinutes: 30,
        })),
        practitioners: [{ id: 'ana', name: 'Ana' }],
      }),
    );
    fixture = TestBed.createComponent(PublicBooking);
    fixture.componentRef.setInput('slug', 'gabinete');
    fixture.detectChanges();
    await settle();
    const search = fixture.nativeElement.querySelector('input[type="search"]') as HTMLInputElement;
    search.value = 'inexistente';
    search.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(text()).toContain('Nenhum serviço encontrado');
    click('Limpar pesquisa');
    expect(text()).not.toContain('Nenhum serviço encontrado');
    expect(text()).toContain('Serviço 0');
  });
});
