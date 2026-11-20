import { TestBed } from '@angular/core/testing';
import { of, Subject } from 'rxjs';
import { ToastService } from '../../shared/ui/toast';
import { OnlineBookingApi, PendingOnlineRequest } from '../online-booking/online-booking-api';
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
  const api = { pending: vi.fn(), approve: vi.fn(), decline: vi.fn() };

  beforeEach(() => {
    vi.resetAllMocks();
    api.approve.mockReturnValue(of({}));
    TestBed.configureTestingModule({
      imports: [OnlineRequests],
      providers: [{ provide: OnlineBookingApi, useValue: api }],
    });
  });

  async function start(value: PendingOnlineRequest) {
    api.pending.mockReturnValue(of([value]));
    const fixture = TestBed.createComponent(OnlineRequests);
    fixture.componentRef.setInput('timeZone', 'Europe/Lisbon');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  const accept = (root: HTMLElement) =>
    Array.from(root.querySelectorAll('button'))
      .find((x) => x.textContent?.includes('Aceitar'))!
      .click();

  it('asks nothing when the contact is new, and keeps the new record', async () => {
    const fixture = await start(request);
    expect(fixture.nativeElement.textContent).not.toContain('Que ficha usar');
    accept(fixture.nativeElement);
    expect(api.approve).toHaveBeenCalledWith(request, undefined);
  });

  it('keeps the new record by default even when a duplicate exists', async () => {
    const value = {
      ...request,
      possibleDuplicates: [{ id: 'antiga', name: 'Maria S.', phone: '+351912000001', email: null }],
    };
    const fixture = await start(value);
    expect(fixture.nativeElement.textContent).toContain('Que ficha usar');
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
    expect(TestBed.inject(ToastService).toasts()).toEqual([
      expect.objectContaining({ message: 'Pedido recusado.', tone: 'success' }),
    ]);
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
});
