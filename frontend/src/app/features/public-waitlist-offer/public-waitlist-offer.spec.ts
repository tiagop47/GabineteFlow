import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import { apiInterceptor, PUBLIC_ANONYMOUS } from '../../core/auth';
import { PublicWaitlistOffer } from './public-waitlist-offer';
import type { PublicWaitlistOfferView } from './public-waitlist-offer.api';

describe('Oferta pública de vaga', () => {
  const base = '/api/public/waitlist-offers';
  const endpoint = `${base}/exemplo%2Fa%2Bb`;
  const pending: PublicWaitlistOfferView = {
    clinicName: 'Gabinete de teste',
    serviceName: 'Consulta de avaliação',
    practitionerName: 'Profissional de teste',
    startsAt: '2030-01-07T00:15:00Z',
    endsAt: '2030-01-07T00:45:00Z',
    timeZone: 'Atlantic/Azores',
    expiresAt: '2030-01-06T00:10:00Z',
    status: 'Pending',
    slotAvailable: true,
    canClaim: true,
    canDecline: true,
    waitlistEntryRemoved: false,
  };
  const claimed = {
    ...pending,
    status: 'Claimed' as const,
    slotAvailable: false,
    canClaim: false,
    canDecline: false,
  };
  let fixture: ComponentFixture<PublicWaitlistOffer>;
  let http: HttpTestingController;
  let page: HTMLElement;
  const params = new BehaviorSubject(convertToParamMap({}));
  const text = (selector = 'main') =>
    page.querySelector(selector)?.textContent?.replace(/\s+/g, ' ').trim();
  const button = (label: string) =>
    Array.from(page.querySelectorAll('button')).find((b) => b.textContent?.trim() === label)!;
  const click = (label: string) => {
    button(label).click();
    fixture.detectChanges();
  };
  const checkbox = () => page.querySelector<HTMLInputElement>('input[type="checkbox"]')!;

  beforeEach(() => {
    params.next(convertToParamMap({ token: 'exemplo/a+b' }));
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([apiInterceptor])),
        provideHttpClientTesting(),
        { provide: ActivatedRoute, useValue: { paramMap: params } },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(PublicWaitlistOffer);
    page = fixture.nativeElement;
    fixture.detectChanges();
  });

  afterEach(() => http.verify());

  function load(item = pending, url = endpoint) {
    const request = http.expectOne({ method: 'GET', url });
    expect(request.request.context.get(PUBLIC_ANONYMOUS)).toBe(true);
    expect(request.request.headers.has('X-Establishment-Id')).toBe(false);
    request.flush(item);
    fixture.detectChanges();
  }

  function post(action: 'claim' | 'decline', url = endpoint) {
    http.expectOne('/api/auth/csrf').flush({ token: 'csrf-test' });
    const request = http.expectOne({ method: 'POST', url: `${url}/${action}` });
    expect(request.request.headers.get('X-CSRF-TOKEN')).toBe('csrf-test');
    expect(request.request.headers.get('Idempotency-Key')).toMatch(
      /^[a-f\d]{8}-[a-f\d]{4}-4[a-f\d]{3}-[89ab][a-f\d]{3}-[a-f\d]{12}$/i,
    );
    return request;
  }

  it('anuncia o carregamento e apresenta o horário e o prazo no fuso do gabinete', () => {
    expect(text('main h1')).toBe('Oferta de vaga');
    expect(text('[role="status"][aria-live="polite"]')).toContain('A carregar');
    expect(page.querySelector('gf-skeleton')).not.toBeNull();
    expect(page.querySelector('button')).toBeNull();
    load();
    expect(text()).toContain(pending.clinicName);
    expect(text()).toContain(pending.serviceName);
    expect(text()).toContain(pending.practitionerName);
    expect(text('time')).toContain('6 de janeiro');
    expect(text()).toContain('Das 23:15 às 23:45');
    expect(text()).toContain('Hora dos Açores');
    expect(text(`time[datetime="${pending.expiresAt}"]`)).toContain('05/01/2030');
    expect(text(`time[datetime="${pending.expiresAt}"]`)).toContain('23:10');
    expect(text()).not.toContain('exemplo');
    expect(button('Aceitar vaga').disabled).toBe(false);
    expect(button('Recusar vaga').disabled).toBe(false);
    expect(checkbox().labels![0].textContent).toContain('Também quero sair da lista de espera');
    expect(checkbox().checked).toBe(false);
  });

  it('aceita uma única vez e devolve o foco ao título com o resumo da marcação', async () => {
    load();
    const accept = button('Aceitar vaga');
    accept.click();
    accept.click();
    fixture.detectChanges();
    const request = post('claim');
    expect(request.request.body).toEqual({});
    expect(accept.disabled).toBe(true);
    expect(accept.getAttribute('aria-busy')).toBe('true');
    expect(button('Recusar vaga').disabled).toBe(true);
    expect(checkbox().disabled).toBe(true);
    expect(text('[aria-live="polite"]')).toContain('A aceitar');
    request.flush({ offer: claimed, alreadyApplied: false });
    fixture.detectChanges();
    await fixture.whenStable();
    expect(document.activeElement).toBe(page.querySelector('h1'));
    expect(text('gf-alert [role="status"]')).toContain('Vaga confirmada!');
    expect(text()).toContain(claimed.serviceName);
    expect(page.querySelector('button, input')).toBeNull();
  });

  it.each([false, true])(
    'recusa com saída da lista = %s e apresenta a decisão registada',
    (remove) => {
      load();
      if (remove) checkbox().click();
      click('Recusar vaga');
      const request = post('decline');
      expect(request.request.body).toEqual({ removeFromWaitlist: remove });
      expect(button('Aceitar vaga').disabled).toBe(true);
      expect(checkbox().disabled).toBe(true);
      expect(text('[aria-live="polite"]')).toContain('A recusar');
      request.flush({
        offer: { ...claimed, status: 'Declined', waitlistEntryRemoved: remove },
        alreadyApplied: false,
      });
      fixture.detectChanges();
      expect(text('gf-alert')).toContain('Vaga recusada.');
      expect(text('gf-alert')).toContain(remove ? 'Saiu da lista' : 'Continua na lista');
      expect(page.querySelector('button, input')).toBeNull();
    },
  );

  it.each([
    { status: 'Claimed', label: 'Vaga confirmada!' },
    { status: 'Expired', label: 'Esta vaga já foi preenchida ou expirou.' },
    { status: 'Pending', label: 'Esta vaga está indisponível neste momento.' },
    { status: 'Cancelled', label: 'Esta oferta foi cancelada pelo gabinete.' },
    { status: 'Declined', label: 'Continua na lista de espera.' },
  ] as const)('explica $status sem permitir ações numa vaga indisponível', ({ status, label }) => {
    load({ ...claimed, status });
    expect(text('gf-alert')).toContain(label);
    expect(page.querySelector('button, input')).toBeNull();
  });

  it('permite recusar e sair da lista quando a vaga está indisponível', () => {
    load({ ...pending, slotAvailable: false, canClaim: false });
    expect(text('gf-alert')).toContain('Esta vaga está indisponível neste momento.');
    expect(button('Aceitar vaga')).toBeUndefined();
    expect(button('Recusar vaga').disabled).toBe(false);
    expect(checkbox().disabled).toBe(false);
    checkbox().click();
    click('Recusar vaga');
    const request = post('decline');
    expect(request.request.body).toEqual({ removeFromWaitlist: true });
    request.flush({
      offer: { ...claimed, status: 'Declined', waitlistEntryRemoved: true },
      alreadyApplied: false,
    });
    fixture.detectChanges();
    expect(text('gf-alert')).toContain('Saiu da lista de espera.');
  });

  it('respeita permissões individuais e assinala o dia de fim se passar da meia-noite', () => {
    load({ ...pending, canClaim: false, endsAt: '2030-01-07T01:15:00Z' });
    expect(text()).toContain('7 de janeiro');
    expect(button('Aceitar vaga')).toBeUndefined();
    expect(button('Recusar vaga')).toBeDefined();
    params.next(convertToParamMap({ token: 'outra' }));
    load({ ...pending, canDecline: false }, `${base}/outra`);
    expect(button('Aceitar vaga')).toBeDefined();
    expect(button('Recusar vaga')).toBeUndefined();
    expect(checkbox()).toBeNull();
  });

  it.each([
    { status: 404, label: 'Ligação inválida ou não encontrada.' },
    { status: 410, label: 'Esta oferta de vaga já expirou.' },
  ])('oculta detalhes e ações após $status na leitura e no envio', ({ status, label }) => {
    http.expectOne(endpoint).flush({ detail: 'interno' }, { status, statusText: 'Error' });
    fixture.detectChanges();
    expect(text('[role="alert"]')).toBe(label);
    expect(text()).not.toContain('interno');
    expect(page.querySelector('button')).toBeNull();

    params.next(convertToParamMap({ token: 'nova' }));
    load(pending, `${base}/nova`);
    click('Aceitar vaga');
    post('claim', `${base}/nova`).flush(null, { status, statusText: 'Error' });
    fixture.detectChanges();
    expect(text('[role="alert"]')).toBe(label);
    expect(text()).not.toContain(pending.clinicName);
    expect(page.querySelector('button, input')).toBeNull();
  });

  it('atualiza o estado no fim do prazo sem criar uma marcação', () => {
    vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'] });
    try {
      vi.setSystemTime(new Date('2030-01-06T00:09:55Z'));
      load();
      vi.advanceTimersByTime(6000);
      load({ ...claimed, status: 'Expired' });
      expect(text('gf-alert')).toContain('Esta vaga já foi preenchida ou expirou.');
      expect(page.querySelector('button, input')).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });

  it('explica o conflito ao aceitar e atualiza o resumo sem repetir a escrita', () => {
    load();
    click('Aceitar vaga');
    post('claim').flush(null, { status: 409, statusText: 'Conflict' });
    fixture.detectChanges();
    expect(text('[role="alert"]')).toBe(
      'A disponibilidade da vaga pode ter mudado. Consulte o estado atualizado abaixo.',
    );
    expect(page.querySelector('button')).toBeNull();
    load({ ...claimed, status: 'Cancelled' });
    expect(text()).toContain('Esta oferta foi cancelada pelo gabinete.');
    expect(page.querySelector('button')).toBeNull();
    http.expectNone({ method: 'POST', url: `${endpoint}/claim` });
  });

  it('recupera de falhas de rede e limites de pedidos sem repetir automaticamente', () => {
    http.expectOne(endpoint).error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(text('[role="alert"]')).toContain('ligação');
    click('Tentar novamente');
    http.expectOne(endpoint).flush(null, { status: 429, statusText: 'Too Many Requests' });
    fixture.detectChanges();
    expect(text('[role="alert"]')).toContain('Aguarde');
    click('Tentar novamente');
    load();
    expect(page.querySelector('[role="alert"]')).toBeNull();
  });

  it('repete a aceitação com a mesma chave após perda de resposta e reconhece o resultado', () => {
    load();
    click('Aceitar vaga');
    const first = post('claim');
    first.error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(text('[role="alert"]')).toContain('ligação');
    click('Aceitar vaga');
    const retry = post('claim');
    expect(retry.request.headers.get('Idempotency-Key')).toBe(
      first.request.headers.get('Idempotency-Key'),
    );
    retry.flush({ offer: claimed, alreadyApplied: true });
    fixture.detectChanges();
    expect(text('gf-alert')).toContain('Vaga confirmada!');
    expect(page.querySelector('[role="alert"], button')).toBeNull();
  });

  it('separa chaves por ação e escolha de saída mesmo após repetir a recusa', () => {
    load();
    const attempt = (action: 'claim' | 'decline') => {
      click(action === 'claim' ? 'Aceitar vaga' : 'Recusar vaga');
      const request = post(action);
      request.flush(null, { status: 429, statusText: 'Too Many Requests' });
      fixture.detectChanges();
      return request.request.headers.get('Idempotency-Key');
    };
    const keep = attempt('decline');
    expect(attempt('decline')).toBe(keep);
    checkbox().click();
    const remove = attempt('decline');
    expect(remove).not.toBe(keep);
    expect(checkbox().checked).toBe(true);
    const claim = attempt('claim');
    expect(new Set([keep, remove, claim]).size).toBe(3);
    expect(attempt('decline')).toBe(remove);
  });

  it('cancela pedidos ao mudar de ligação, apaga a escolha e a chave e cancela ao destruir', () => {
    const initial = http.expectOne(endpoint);
    params.next(convertToParamMap({ token: 'segunda' }));
    expect(initial.cancelled).toBe(true);
    load(pending, `${base}/segunda`);
    checkbox().click();
    click('Recusar vaga');
    const first = post('decline', `${base}/segunda`);
    params.next(convertToParamMap({ token: 'terceira' }));
    fixture.detectChanges();
    expect(first.cancelled).toBe(true);
    expect(text()).not.toContain(pending.clinicName);
    load(pending, `${base}/terceira`);
    expect(checkbox().checked).toBe(false);
    checkbox().click();
    click('Recusar vaga');
    const second = post('decline', `${base}/terceira`);
    expect(second.request.headers.get('Idempotency-Key')).not.toBe(
      first.request.headers.get('Idempotency-Key'),
    );
    fixture.destroy();
    expect(second.cancelled).toBe(true);
    params.next(convertToParamMap({ token: 'outra' }));
  });

  it('rejeita segmentos de caminho vazios ou relativos sem contactar a API', () => {
    load();
    for (const token of ['', '.', '..']) {
      params.next(convertToParamMap({ token }));
      fixture.detectChanges();
      expect(text('[role="alert"]')).toBe('Ligação inválida ou não encontrada.');
      expect(page.querySelector('button')).toBeNull();
    }
  });
});
