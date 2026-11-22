import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { addDays, today } from '../../core/clinic-time';
import { PublicCrashState } from '../../core/public-error-handler';
import { OnlineBookingApi, OnlineBookingReceipt, PublicSlot } from './online-booking-api';
import { encodeBookingResume } from './booking-resume';
import { PublicBooking } from './public-booking';

describe('Marcação online para o cliente', () => {
  let fixture: ComponentFixture<PublicBooking>;
  const api = { page: vi.fn(), slots: vi.fn(), request: vi.fn() };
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
  const text = () => (fixture.nativeElement as HTMLElement).textContent ?? '';
  const buttons = () =>
    Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button'));
  const click = (label: string) => {
    const button = buttons().find((b) => b.textContent?.includes(label));
    expect(button, label).toBeDefined();
    button!.click();
    fixture.detectChanges();
  };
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
    const consent = fixture.nativeElement.querySelector(
      'input[type="checkbox"]',
    ) as HTMLInputElement;
    consent.click();
    fixture.nativeElement
      .querySelector('form')
      .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle();
  }
  beforeEach(async () => {
    vi.resetAllMocks();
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

  it('envia o pedido iniciado na conta pela sessão do portal e mostra acesso aos pedidos', async () => {
    fixture.componentRef.setInput('conta', '1');
    fixture.detectChanges();
    await review();
    click('Enviar pedido de marcação');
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
    expect(text()).toContain('Os meus pedidos');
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
    expect(links.some((a) => a.textContent?.includes('Ver página do gabinete'))).toBe(true);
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
    click('Enviar pedido de marcação');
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
      }),
    );
    req.flush(receipt);
    await settle();
    expect(text()).toContain('ABC12345');
    expect(text()).toContain('A consulta ainda não está confirmada');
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
    click('Enviar pedido de marcação');
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'portal-csrf' });
    await settle();
    const req = http.expectOne('/api/patient-portal/session/gabinete/requests');
    req.flush(receipt);
    await settle();
    expect(req.request.body.phone).toBe(expected);
    expect(reviewedPhone).toBe(expected);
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
    TestBed.inject(HttpTestingController)
      .expectOne('/api/patient-portal/session/gabinete')
      .flush({ token: 'portal-csrf' });
    await settle();
    expect(fixture.nativeElement.querySelector('aside').textContent).toContain('Com Rui');
  });
  it('mostra cartões por profissional com a primeira vaga ordenada, usando uma só leitura', async () => {
    api.slots.mockReturnValue(
      of([{ ...slot, startsAt: '2026-11-01T12:00:00Z', endsAt: '2026-11-01T12:30:00Z' }, slot]),
    );
    click('Avaliação');
    await settle();
    const cards = fixture.nativeElement.querySelectorAll('gf-public-availability article');
    expect(cards).toHaveLength(2);
    expect(cards[0].textContent).toContain('Próxima vaga neste dia');
    expect(cards[0].textContent).toContain('09:00');
    expect(cards[1].textContent).toContain('Sem vagas neste dia');
    expect(api.slots).toHaveBeenCalledTimes(1);
    click('Pedir este horário');
    await settle();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/patient-portal/session/gabinete')
      .flush({ token: 'portal-csrf' });
    await settle();
    expect(fixture.nativeElement.querySelector('aside').textContent).toContain('Com Ana');
    expect(api.request).not.toHaveBeenCalled();
  });
  it('não anuncia ausência de vagas nos cartões durante carga ou erro', async () => {
    const pending = new Subject<PublicSlot[]>();
    api.slots.mockReturnValue(pending);
    click('Avaliação');
    expect(fixture.nativeElement.querySelector('gf-public-availability').textContent).toContain(
      'A procurar vagas',
    );
    expect(text()).not.toContain('Sem vagas neste dia');
    pending.error(new HttpErrorResponse({ status: 503 }));
    await settle();
    expect(fixture.nativeElement.querySelector('gf-public-availability').textContent).toContain(
      'Disponibilidade por verificar',
    );
    expect(text()).not.toContain('Sem vagas neste dia');
    api.slots.mockReturnValue(of([slot]));
    click('Tentar carregar horários novamente');
    await settle();
    expect(text()).toContain('Próxima vaga neste dia');
  });
  it('atualiza os cartões sem repetir pedidos de marcação', async () => {
    click('Avaliação');
    await settle();
    buttons()
      .find((button) => button.getAttribute('aria-pressed') === 'true')!
      .click();
    await settle();
    expect(api.slots).toHaveBeenCalledTimes(1);
    expect(text()).toContain('Próxima vaga neste dia');
    api.slots.mockReturnValue(of([]));
    click('Atualizar horários');
    await settle();
    expect(api.slots).toHaveBeenCalledTimes(2);
    expect(text()).toContain('Sem vagas neste dia');
    expect(text()).not.toContain('Próxima vaga neste dia');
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
  it('mantém dados e chave depois de resposta incerta, sem repetir automaticamente', async () => {
    await review();
    const http = TestBed.inject(HttpTestingController);
    click('Enviar pedido de marcação');
    http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'portal-csrf' });
    await settle();
    const first = http.expectOne('/api/patient-portal/session/gabinete/requests');
    first.error(new ProgressEvent('error'), { status: 0, statusText: 'Unknown Error' });
    await settle();
    expect(text()).toContain('Verifique a ligação');

    click('Enviar pedido de marcação');
    http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'portal-csrf' });
    await settle();
    const second = http.expectOne('/api/patient-portal/session/gabinete/requests');
    expect(second.request.headers.get('Idempotency-Key')).toBe(
      first.request.headers.get('Idempotency-Key'),
    );
    second.flush(receipt);
    await settle();
  });
  it('bloqueia cliques repetidos enquanto envia', async () => {
    await review();
    const http = TestBed.inject(HttpTestingController);
    click('Enviar pedido de marcação');
    http.expectOne('/api/patient-portal/session/gabinete').flush({ token: 'portal-csrf' });
    await settle();
    const req = http.expectOne('/api/patient-portal/session/gabinete/requests');
    click('A enviar pedido');
    http.expectNone('/api/patient-portal/session/gabinete/requests');
    req.flush(receipt);
    await settle();
  });
  it('volta aos horários no conflito e conserva os dados para a nova escolha', async () => {
    await review();
    const http = TestBed.inject(HttpTestingController);
    click('Enviar pedido de marcação');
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
    await settle();
    expect(fixture.nativeElement.querySelector('#step-title')?.textContent).toContain(
      'Rever pedido',
    );
    expect(text()).toContain('Maria Silva');
  });
  it('não avança com dados inválidos e pede autorização de contacto', async () => {
    await openIdentification(true);
    fixture.nativeElement
      .querySelector('form')
      .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle();
    expect(text()).toContain('Verifique o número');
    expect(text()).toContain('É necessário autorizar');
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
    expect(text()).toContain('Voltar ao início');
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
      click('Enviar pedido de marcação');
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

  it('bloqueia envio anónimo no passo de identificação e mostra Entrar/Criar conta com retomar', async () => {
    click('Avaliação');
    await settle();
    click('09:00');
    await settle();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/patient-portal/session/gabinete')
      .flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();
    expect(text()).toContain('Entre na sua Área de Cliente para concluir o pedido');
    const links = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('a')).filter(
      (a) => ['Entrar', 'Criar conta'].some((l) => a.textContent?.includes(l)),
    );
    expect(links).toHaveLength(2);
    for (const link of links) {
      expect(link.getAttribute('href')).toContain('/marcar/gabinete/conta');
      expect(link.getAttribute('href')).toContain('retomar=');
    }
    expect(fixture.nativeElement.querySelector('form')).toBeNull();
  });

  it('pré-preenche apenas campos vazios com contacto da sessão e auto-avança para revisão sem consentimento automático', async () => {
    click('Avaliação');
    await settle();
    click('09:00');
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
    expect(text()).toContain('Maria Silva');
    expect(text()).toContain('+351912345678');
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
  });

  it('mantém na identificação quando faltam dados obrigatórios, sem consentimento automático', async () => {
    click('Avaliação');
    await settle();
    click('09:00');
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
    click('Enviar pedido de marcação');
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
    click('Enviar pedido de marcação');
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
    expect(fixture.nativeElement.querySelector('aside')?.textContent).toContain('09:00');
  });
});
