import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { OnlineBookingApi, PendingOnlineRequest } from '../online-booking/online-booking-api';
import { OnlineRequests } from './online-requests';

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
});
