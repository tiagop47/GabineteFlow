import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, Subject, throwError } from 'rxjs';
import {
  OnlineBookingApi,
  PendingOnlineRequest,
  PublicSlot,
} from '../online-booking/online-booking-api';
import { OnlineRequests } from './online-requests';

const originalShowModal = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'showModal');
beforeEach(() =>
  Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
    configurable: true,
    value: vi.fn(),
  }),
);
afterEach(() => {
  if (originalShowModal)
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', originalShowModal);
  else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
});

const request: PendingOnlineRequest = {
  id: 'r1',
  version: 2,
  startsAt: '2026-11-09T09:00:00Z',
  endsAt: '2026-11-09T09:30:00Z',
  patientId: 'novo',
  patientName: 'Maria Silva',
  patientPhone: '912000001',
  patientEmail: null,
  serviceName: 'Avaliação',
  practitionerName: 'Ana',
};

describe('Online requests', () => {
  const confirmation = (root: HTMLElement) =>
    root.querySelector('.online-requests-panel dialog > * [role="status"]')?.textContent?.trim();
  const api = {
    pending: vi.fn(),
    approve: vi.fn(),
    decline: vi.fn(),
    proposalSlots: vi.fn(),
    propose: vi.fn(),
  };

  beforeEach(() => {
    vi.resetAllMocks();
    api.approve.mockReturnValue(of({}));
    api.proposalSlots.mockReturnValue(of([]));
    api.propose.mockReturnValue(of({}));
    TestBed.configureTestingModule({
      imports: [OnlineRequests],
      providers: [{ provide: OnlineBookingApi, useValue: api }],
    });
  });

  async function start(value: PendingOnlineRequest) {
    api.pending.mockReturnValue(of([value]));
    const fixture = TestBed.createComponent(OnlineRequests);
    fixture.componentRef.setInput('timeZone', 'Europe/Lisbon');
    fixture.componentRef.setInput('initiallyOpen', true);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  const accept = (root: HTMLElement) =>
    Array.from(root.querySelectorAll('button'))
      .find((x) => x.textContent?.includes('Aceitar'))!
      .click();

  it('mantém a fila fechada até abrir o diálogo pelo botão com a contagem', async () => {
    api.pending.mockReturnValue(of([request]));
    const fixture = TestBed.createComponent(OnlineRequests);
    fixture.componentRef.setInput('timeZone', 'Europe/Lisbon');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    const trigger = html.querySelector<HTMLButtonElement>('[aria-haspopup="dialog"]')!;
    expect(trigger?.textContent?.trim()).toBe('Pedidos · 1');
    expect(html.textContent).not.toContain(request.patientName);
    trigger.click();
    fixture.detectChanges();
    expect(html.querySelector('dialog')?.textContent).toContain(request.patientName);
  });

  it.each([
    { state: 'vazio', items: [] },
    { state: 'lista', items: [request] },
  ])('mantém a região da primeira carga até apresentar o estado $state', async ({ items }) => {
    const pending = new Subject<PendingOnlineRequest[]>();
    api.pending.mockReturnValue(pending);
    const fixture = TestBed.createComponent(OnlineRequests);
    fixture.componentRef.setInput('timeZone', 'Europe/Lisbon');
    fixture.componentRef.setInput('initiallyOpen', true);
    fixture.detectChanges();

    const html = fixture.nativeElement as HTMLElement;
    const section = html.querySelector('dialog')!;
    expect(section.querySelector('h2')?.textContent).toContain('Pedidos de marcação online');
    const body = section.querySelector('[aria-busy="true"]')!;
    expect(body.querySelector('gf-skeleton')).not.toBeNull();
    expect(html.querySelector('[role="status"]')?.textContent).toContain('A carregar');
    expect(section.textContent).not.toContain('Sem pedidos');

    pending.next(items);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(html.querySelector('dialog')).toBe(section);
    expect(section.querySelector('[aria-busy="false"]')).toBe(body);
    expect(body.querySelector('gf-skeleton')).toBeNull();
    expect(body.textContent).toContain(items.length ? request.patientName : 'Sem pedidos');
    expect(html.querySelector('[role="status"]')?.textContent).toContain(
      items.length ? 'Um pedido por tratar.' : 'Sem pedidos por tratar.',
    );
  });

  it('recupera de uma falha de leitura com uma única tentativa em curso', async () => {
    const pending = new Subject<PendingOnlineRequest[]>();
    api.pending
      .mockReturnValueOnce(throwError(() => new Error('offline')))
      .mockReturnValueOnce(pending);
    const fixture = TestBed.createComponent(OnlineRequests);
    fixture.componentRef.setInput('timeZone', 'Europe/Lisbon');
    fixture.componentRef.setInput('initiallyOpen', true);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const html = fixture.nativeElement as HTMLElement;
    const section = html.querySelector('dialog')!;
    const body = section.querySelector('[aria-busy="false"]')!;
    const retry = buttons(html, 'Tentar novamente')[0];
    retry.focus();
    retry.click();
    retry.click();
    fixture.detectChanges();
    expect(retry.getAttribute('aria-disabled')).toBe('true');
    expect(document.activeElement).toBe(retry);
    expect(api.pending).toHaveBeenCalledTimes(2);
    expect(section.querySelector('[aria-busy="true"]')).toBe(body);
    expect(html.querySelector('[role="status"]')?.textContent).toContain('A carregar');

    pending.next([request]);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(html.textContent).toContain(request.patientName);
    expect(section.querySelector('[aria-busy="false"]')).toBe(body);
    expect(document.activeElement).toBe(body);
    expect(buttons(html, 'Tentar novamente')).toHaveLength(0);
  });

  it('asks nothing when the contact is new, and keeps the new record', async () => {
    const fixture = await start(request);
    expect(fixture.nativeElement.textContent).not.toContain('Que ficha usar');
    accept(fixture.nativeElement);
    expect(api.approve).toHaveBeenCalledWith(request, undefined);
  });

  it('exige uma escolha explícita para criar ficha nova se houver um possível duplicado', async () => {
    const value = {
      ...request,
      possibleDuplicates: [{ id: 'antiga', name: 'Maria S.', phone: '+351912000001', email: null }],
    };
    const fixture = await start(value);
    const html = fixture.nativeElement as HTMLElement;
    expect(html.textContent).toContain('Que ficha usar');
    expect(html.querySelector('input[type="radio"]:checked')).toBeNull();
    expect(buttons(html, 'Aceitar')[0].disabled).toBe(true);
    accept(html);
    await fixture.componentInstance['approve'](value);
    expect(api.approve).not.toHaveBeenCalled();
    html.querySelector<HTMLInputElement>('input[type="radio"]')!.click();
    fixture.detectChanges();
    expect(buttons(html, 'Aceitar')[0].disabled).toBe(false);
    accept(fixture.nativeElement);
    expect(api.approve).toHaveBeenCalledWith(value, undefined);
  });

  it('uses the existing record when the reception chooses it', async () => {
    const value = {
      ...request,
      possibleDuplicates: [{ id: 'antiga', name: 'Maria S.', phone: null, email: null }],
    };
    const fixture = await start(value);
    const radios = fixture.nativeElement.querySelectorAll('input[type="radio"]');
    radios[1].click();
    fixture.detectChanges();
    accept(fixture.nativeElement);
    expect(api.approve).toHaveBeenCalledWith(value, 'antiga');
  });

  const buttons = (root: HTMLElement, label: string) =>
    Array.from(root.querySelectorAll('button')).filter(
      (x) => x.textContent?.trim() === label || x.textContent?.includes(label),
    );

  it('recusa apenas depois de confirmar e cancela sem tocar na API', async () => {
    const fixture = await start(request);
    buttons(fixture.nativeElement, 'Recusar')[0].click();
    fixture.detectChanges();

    expect(api.decline).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('Não é possível anular');

    buttons(fixture.nativeElement, 'Manter pedido')[0].click();
    fixture.detectChanges();

    expect(api.decline).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).not.toContain('Não é possível anular');
  });

  it('confirma a recusa e volta à lista sem deixar o pedido aberto', async () => {
    api.decline.mockReturnValue(of({}));
    const fixture = await start(request);
    buttons(fixture.nativeElement, 'Recusar')[0].click();
    fixture.detectChanges();
    buttons(fixture.nativeElement, 'Recusar pedido')[0].click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.decline).toHaveBeenCalledWith(request);
    expect(fixture.nativeElement.textContent).not.toContain('Não é possível anular');
    expect(confirmation(fixture.nativeElement)).toBe('Pedido recusado.');
  });

  it('ignora duplo clique em Aceitar, mantém cada linha bloqueada em paralelo e descarta leituras antigas', async () => {
    const requestB: PendingOnlineRequest = {
      ...request,
      id: 'r2',
      patientName: 'João Costa',
    };
    const approveA = new Subject<unknown>();
    const approveB = new Subject<unknown>();
    const pendingAfterA = new Subject<PendingOnlineRequest[]>();
    const pendingAfterB = new Subject<PendingOnlineRequest[]>();

    api.pending
      .mockReturnValueOnce(of([request, requestB]))
      .mockReturnValueOnce(pendingAfterA)
      .mockReturnValueOnce(pendingAfterB);
    api.approve.mockReturnValueOnce(approveA).mockReturnValueOnce(approveB);

    const fixture = TestBed.createComponent(OnlineRequests);
    fixture.componentRef.setInput('timeZone', 'Europe/Lisbon');
    fixture.componentRef.setInput('initiallyOpen', true);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const component = fixture.componentInstance as unknown as {
      approve(item: PendingOnlineRequest): Promise<void>;
      isBusy(id: string): boolean;
      requests(): PendingOnlineRequest[];
    };

    const callA1 = component.approve(request);
    const callA2 = component.approve(request);
    expect(api.approve).toHaveBeenCalledTimes(1);

    // Approving B while A is still in flight keeps BOTH A and B busy.
    const callB = component.approve(requestB);
    expect(api.approve).toHaveBeenCalledTimes(2);
    expect(component.isBusy('r1')).toBe(true);
    expect(component.isBusy('r2')).toBe(true);

    // A second click on A while B is also running must still be ignored.
    await component.approve(request);
    expect(api.approve).toHaveBeenCalledTimes(2);

    approveA.next({});
    approveA.complete();
    await Promise.resolve();
    expect(component.isBusy('r1')).toBe(false);
    expect(component.isBusy('r2')).toBe(true);

    approveB.next({});
    approveB.complete();
    await Promise.resolve();

    // Newer load resolves first; older load resolves later and must be discarded.
    pendingAfterB.next([]);
    pendingAfterB.complete();
    await callB;
    pendingAfterA.next([requestB]);
    pendingAfterA.complete();
    await Promise.all([callA1, callA2]);

    expect(component.requests()).toEqual([]);
  });

  it('oculta Propor outro horário em pedidos anónimos e mostra resumo e Alterar proposta quando já existe proposta', async () => {
    const anonFixture = await start({ ...request, canProposeInPortal: false });
    expect(anonFixture.nativeElement.textContent).not.toContain('Propor outro horário');
    expect(anonFixture.nativeElement.textContent).not.toContain('Alterar proposta');

    const proposed: PendingOnlineRequest = {
      ...request,
      canProposeInPortal: true,
      proposalStatus: 'Proposed',
      proposalVersion: 1,
      proposedStartsAt: '2099-05-12T10:00:00Z',
      proposedEndsAt: '2099-05-12T10:30:00Z',
      proposalExpiresAt: '2099-05-11T18:00:00Z',
    };
    const proposedFixture = await start(proposed);
    expect(proposedFixture.nativeElement.textContent).toContain('Proposta enviada');
    expect(proposedFixture.nativeElement.textContent).toContain(
      'A vaga só fica reservada quando o cliente aceitar.',
    );
    expect(buttons(proposedFixture.nativeElement, 'Alterar proposta')).toHaveLength(1);
  });

  it('propõe horário exato retornado pelo servidor, bloqueia duplo clique e descarta vagas antigas', async () => {
    const portalRequest: PendingOnlineRequest = {
      ...request,
      startsAt: '2099-05-10T09:00:00Z',
      endsAt: '2099-05-10T09:30:00Z',
      canProposeInPortal: true,
    };
    const staleSlots = new Subject<PublicSlot[]>();
    const freshSlot: PublicSlot = {
      practitionerId: 'p1',
      practitionerName: 'Ana',
      startsAt: '2099-05-11T14:00:00+01:00',
      endsAt: '2099-05-11T14:30:00+01:00',
    };
    const proposeResponse = new Subject<PendingOnlineRequest>();
    api.proposalSlots.mockReturnValueOnce(staleSlots).mockReturnValueOnce(of([freshSlot]));
    api.propose.mockReturnValueOnce(proposeResponse);

    const fixture = await start(portalRequest);
    buttons(fixture.nativeElement, 'Propor outro horário')[0].click();
    fixture.detectChanges();
    expect(api.proposalSlots).toHaveBeenCalledWith('r1', '2099-05-10');

    // Step to next day before the first response arrives.
    buttons(fixture.nativeElement, 'Dia seguinte')[0].click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.proposalSlots).toHaveBeenCalledWith('r1', '2099-05-11');

    // Late response for previous day must be discarded.
    staleSlots.next([
      {
        practitionerId: 'p1',
        practitionerName: 'Ana',
        startsAt: '2099-05-10T08:00:00+01:00',
        endsAt: '2099-05-10T08:30:00+01:00',
      },
    ]);
    staleSlots.complete();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('14:00');
    expect(fixture.nativeElement.textContent).not.toContain('08:00');

    buttons(fixture.nativeElement, '14:00')[0].click();
    fixture.detectChanges();

    const submitBtn = buttons(fixture.nativeElement, 'Enviar proposta')[0];
    submitBtn.click();
    submitBtn.click();
    fixture.detectChanges();

    expect(api.propose).toHaveBeenCalledTimes(1);
    expect(api.propose).toHaveBeenCalledWith(portalRequest, '2099-05-11T14:00:00+01:00');
    expect(confirmation(fixture.nativeElement)).toBe('');

    proposeResponse.next({ ...portalRequest, version: 3, proposalStatus: 'Proposed' });
    proposeResponse.complete();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(confirmation(fixture.nativeElement)).toBe('Proposta enviada.');
  });

  it('mantém diálogo aberto e recarrega vagas em conflito 409 ao propor', async () => {
    const portalRequest: PendingOnlineRequest = {
      ...request,
      startsAt: '2099-05-10T09:00:00Z',
      endsAt: '2099-05-10T09:30:00Z',
      canProposeInPortal: true,
    };
    const slot: PublicSlot = {
      practitionerId: 'p1',
      practitionerName: 'Ana',
      startsAt: '2099-05-10T10:00:00+01:00',
      endsAt: '2099-05-10T10:30:00+01:00',
    };
    api.proposalSlots.mockReturnValue(of([slot]));
    api.propose.mockReturnValue(
      throwError(
        () =>
          new HttpErrorResponse({
            status: 409,
            error: { code: 'BookingSlotTaken' },
          }),
      ),
    );

    const fixture = await start(portalRequest);
    buttons(fixture.nativeElement, 'Propor outro horário')[0].click();
    await fixture.whenStable();
    fixture.detectChanges();

    buttons(fixture.nativeElement, '10:00')[0].click();
    fixture.detectChanges();
    buttons(fixture.nativeElement, 'Enviar proposta')[0].click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('Esse horário acabou de ser ocupado');
    expect(document.activeElement?.textContent).toContain('10 de maio');
    expect(api.proposalSlots).toHaveBeenCalledTimes(2);
    expect(confirmation(fixture.nativeElement)).toBe('');
  });

  it('fecha a proposta e mostra o erro na fila quando o pedido já não existe ao propor', async () => {
    const portalRequest: PendingOnlineRequest = {
      ...request,
      startsAt: '2099-05-10T09:00:00Z',
      endsAt: '2099-05-10T09:30:00Z',
      canProposeInPortal: true,
    };
    const slot: PublicSlot = {
      practitionerId: 'p1',
      practitionerName: 'Ana',
      startsAt: '2099-05-10T10:00:00+01:00',
      endsAt: '2099-05-10T10:30:00+01:00',
    };
    api.proposalSlots.mockReturnValue(of([slot]));
    api.propose.mockReturnValue(
      throwError(
        () => new HttpErrorResponse({ status: 404, error: { detail: 'Pedido já tratado.' } }),
      ),
    );

    const fixture = await start(portalRequest);
    buttons(fixture.nativeElement, 'Propor outro horário')[0].click();
    await fixture.whenStable();
    fixture.detectChanges();

    api.pending.mockReturnValue(of([]));
    buttons(fixture.nativeElement, '10:00')[0].click();
    fixture.detectChanges();
    buttons(fixture.nativeElement, 'Enviar proposta')[0].click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('dialog')?.textContent).toContain(
      'O registo pedido não está disponível.',
    );
    expect(buttons(fixture.nativeElement, 'Enviar proposta')).toHaveLength(0);
    expect(confirmation(fixture.nativeElement)).toBe('');
  });

  it('fecha a proposta em vez de a reabrir quando a lista não recarrega após um conflito', async () => {
    const portalRequest: PendingOnlineRequest = {
      ...request,
      startsAt: '2099-05-10T09:00:00Z',
      endsAt: '2099-05-10T09:30:00Z',
      canProposeInPortal: true,
    };
    const slot: PublicSlot = {
      practitionerId: 'p1',
      practitionerName: 'Ana',
      startsAt: '2099-05-10T10:00:00+01:00',
      endsAt: '2099-05-10T10:30:00+01:00',
    };
    api.proposalSlots.mockReturnValue(of([slot]));
    api.propose.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 409, error: { code: 'BookingSlotTaken' } })),
    );

    const fixture = await start(portalRequest);
    buttons(fixture.nativeElement, 'Propor outro horário')[0].click();
    await fixture.whenStable();
    fixture.detectChanges();

    api.pending.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 500 })));
    buttons(fixture.nativeElement, '10:00')[0].click();
    fixture.detectChanges();
    buttons(fixture.nativeElement, 'Enviar proposta')[0].click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(buttons(fixture.nativeElement, 'Enviar proposta')).toHaveLength(0);
    expect(api.proposalSlots).toHaveBeenCalledTimes(1);
  });

  const whatsappLink = (root: HTMLElement) =>
    Array.from(root.querySelectorAll('a')).find((a) => a.getAttribute('href')?.includes('wa.me'));

  it('mostra link WhatsApp com texto de pedido sem dados clínicos', async () => {
    const fixture = await start(request);
    const link = whatsappLink(fixture.nativeElement);
    expect(link).toBeDefined();
    expect(link!.getAttribute('target')).toBe('_blank');
    expect(link!.getAttribute('rel')).toBe('noopener noreferrer');
    const href = link!.getAttribute('href')!;
    expect(href).toContain('https://wa.me/351912000001?text=');
    const message = decodeURIComponent(href.split('text=')[1]);
    expect(message).toContain('Olá Maria,');
    expect(message).toContain('recebemos o seu pedido de marcação');
    expect(message).not.toContain('Avaliação');
  });

  it('oculta o link WhatsApp sem telefone', async () => {
    const fixture = await start({ ...request, patientPhone: null });
    fixture.detectChanges();
    expect(whatsappLink(fixture.nativeElement)).toBeUndefined();
  });

  it('usa o horário proposto quando há contraproposta ativa', async () => {
    const proposed: PendingOnlineRequest = {
      ...request,
      proposalStatus: 'Proposed',
      proposedStartsAt: '2099-05-12T10:00:00Z',
      proposedEndsAt: '2099-05-12T10:30:00Z',
    };
    const fixture = await start(proposed);
    const link = whatsappLink(fixture.nativeElement);
    expect(link).toBeDefined();
    const message = decodeURIComponent(link!.getAttribute('href')!.split('text=')[1]);
    expect(message).toContain('propusemos um novo horário');
    expect(message).toContain('Área de cliente');
    expect(message).toContain('12 de maio');
    expect(message).not.toContain('9 de novembro');
  });

  it('desativa o link WhatsApp e retira o destino enquanto uma ação está em curso', async () => {
    const pending = new Subject<unknown>();
    api.pending.mockReturnValue(of([request]));
    api.approve.mockReturnValue(pending);
    const fixture = TestBed.createComponent(OnlineRequests);
    fixture.componentRef.setInput('timeZone', 'Europe/Lisbon');
    fixture.componentRef.setInput('initiallyOpen', true);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const link = whatsappLink(fixture.nativeElement)!;
    buttons(fixture.nativeElement, 'Aceitar')[0].click();
    fixture.detectChanges();

    expect(link.getAttribute('aria-disabled')).toBe('true');
    expect(link.getAttribute('tabindex')).toBe('-1');
    expect(link.getAttribute('href')).toBeNull();
    expect(link.classList.contains('pointer-events-none')).toBe(true);
    expect(link.classList.contains('opacity-50')).toBe(true);

    pending.next({});
    pending.complete();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(whatsappLink(fixture.nativeElement)!.getAttribute('aria-disabled')).toBeNull();
    expect(whatsappLink(fixture.nativeElement)!.getAttribute('href')).toContain('https://wa.me/');
  });

  it('apresenta o diálogo vazio e devolve o foco ao botão ao fechar', async () => {
    api.pending.mockReturnValue(of([]));
    const fixture = TestBed.createComponent(OnlineRequests);
    fixture.componentRef.setInput('timeZone', 'Europe/Lisbon');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const html = fixture.nativeElement as HTMLElement;
    const trigger = html.querySelector<HTMLButtonElement>('[aria-haspopup="dialog"]')!;
    expect(trigger.textContent?.trim()).toBe('Pedidos · 0');
    expect(html.querySelector('dialog')).toBeNull();
    trigger.click();
    fixture.detectChanges();
    const dialog = html.querySelector('dialog')!;
    expect(dialog.textContent).toContain('Sem pedidos por tratar');
    dialog.querySelector<HTMLButtonElement>('[aria-label="Fechar"]')!.click();
    fixture.detectChanges();
    expect(html.querySelector('dialog')).toBeNull();
    expect(document.activeElement).toBe(trigger);
  });

  it('mantém o diálogo aberto e a recuperação acessível se falhar a atualização após aceitar', async () => {
    const approval = new Subject<unknown>();
    api.approve.mockReturnValue(approval);
    const fixture = await start(request);
    api.pending.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    const html = fixture.nativeElement as HTMLElement;
    accept(html);
    fixture.detectChanges();
    const dialog = html.querySelector('dialog')!;
    expect(dialog.querySelector<HTMLButtonElement>('[aria-label="Fechar"]')?.disabled).toBe(true);
    approval.next({});
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(dialog.querySelector('[role="alert"]')?.textContent).toContain('Tentar novamente');
    });
    expect(html.querySelector('dialog')).toBe(dialog);
    expect(html.querySelector('[aria-haspopup="dialog"]')?.textContent?.trim()).toBe(
      'Pedidos · Erro',
    );
  });

  it('mantém o erro de uma ação acessível após fechar e reabrir a fila', async () => {
    api.approve.mockReturnValue(throwError(() => new Error('offline')));
    const fixture = await start(request);
    const html = fixture.nativeElement as HTMLElement;
    accept(html);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(html.querySelector('dialog [role="alert"]')).not.toBeNull();
    html.querySelector<HTMLButtonElement>('dialog [aria-label="Fechar"]')!.click();
    fixture.detectChanges();
    expect(html.querySelector('dialog')).toBeNull();
    html.querySelector<HTMLButtonElement>('[aria-haspopup="dialog"]')!.click();
    fixture.detectChanges();
    expect(html.querySelector('dialog [role="alert"]')).not.toBeNull();
  });
  it('devolve o foco a Aceitar se a ação falhar e passa para a lista nomeada se o pedido sair', async () => {
    api.approve.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    const fixture = await start(request);
    const html = fixture.nativeElement as HTMLElement;
    const acceptButton = buttons(html, 'Aceitar')[0];
    acceptButton.focus();
    acceptButton.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(html.querySelector('dialog [role="alert"]')).not.toBeNull();
    expect(document.activeElement).toBe(buttons(html, 'Aceitar')[0]);

    api.approve.mockReturnValue(of({}));
    api.pending.mockReturnValue(of([]));
    buttons(html, 'Aceitar')[0].focus();
    buttons(html, 'Aceitar')[0].click();
    await fixture.whenStable();
    fixture.detectChanges();
    const body = html.querySelector<HTMLElement>('dialog [role="group"]')!;
    expect(body.getAttribute('aria-label')).toBe('Pedidos por tratar');
    expect(document.activeElement).toBe(body);
  });

  it('atualiza a contagem no ciclo de atualização da agenda', async () => {
    api.pending.mockReturnValue(of([]));
    const fixture = TestBed.createComponent(OnlineRequests);
    fixture.componentRef.setInput('timeZone', 'Europe/Lisbon');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    const trigger = html.querySelector<HTMLButtonElement>('[aria-haspopup="dialog"]')!;
    expect(trigger.textContent?.trim()).toBe('Pedidos · 0');
    expect(api.pending).toHaveBeenCalledTimes(1);

    api.pending.mockReturnValue(of([request]));
    fixture.componentRef.setInput('refresh', 1);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.pending).toHaveBeenCalledTimes(2);
    expect(trigger.textContent?.trim()).toBe('Pedidos · 1');
  });

  it('avisa a agenda quando a receção fecha os pedidos', async () => {
    const fixture = await start(request);
    const closed = vi.fn();
    fixture.componentInstance.closed.subscribe(closed);
    const html = fixture.nativeElement as HTMLElement;
    html.querySelector<HTMLButtonElement>('dialog [aria-label="Fechar"]')!.click();
    fixture.detectChanges();
    expect(closed).toHaveBeenCalledOnce();
  });
});
