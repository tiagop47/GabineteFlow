import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Session } from '../../core/auth';
import { User } from '../../core/models';
import { ToastService } from '../../shared/ui/toast';
import { PackSeriesBookingDialog } from './pack-series-booking-dialog';

const user: User = {
  id: 'user-1',
  name: 'Utilizador de teste',
  roles: ['Reception'],
  clinicId: 'clinic-1',
  clinicName: 'Gabinete Central',
  timeZone: 'Europe/Lisbon',
};

const pack = {
  id: 'pack-1',
  name: 'Pack 10 sessões',
  serviceId: 'svc-1',
  serviceName: 'Limpeza',
  remainingSessions: 10,
};

function setup() {
  const session = {
    user: signal<User | null>(user),
    isAdmin: () => false,
    can: () => true,
    timeZone: () => 'Europe/Lisbon',
    contextEpoch: signal(0),
  };
  TestBed.configureTestingModule({
    imports: [PackSeriesBookingDialog],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: Session, useValue: session },
    ],
  });
  const fixture = TestBed.createComponent(PackSeriesBookingDialog);
  fixture.componentRef.setInput('open', true);
  fixture.componentRef.setInput('patientId', 'patient-1');
  fixture.componentRef.setInput('pack', pack);
  fixture.detectChanges();
  return fixture;
}

function flushCatalogs(http: HttpTestingController) {
  http.expectOne('/api/services').flush([
    {
      id: 'svc-1',
      name: 'Limpeza',
      durationMinutes: 30,
      price: 25,
      active: true,
    },
  ]);
  http.expectOne('/api/practitioners').flush([{ id: 'pr-1', name: 'Ana', active: true }]);
}

/** Opens the dialog, loads catalogs and picks the only practitioner, leaving a pending preview. */
async function openReady(fixture: ReturnType<typeof setup>) {
  const http = TestBed.inject(HttpTestingController);
  flushCatalogs(http);
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const select = el.querySelector<HTMLSelectElement>('select[name="practitionerId"]')!;
  select.value = 'pr-1';
  select.dispatchEvent(new Event('change'));
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
  return { http, el };
}

function flushPreview(http: HttpTestingController, canCommit = true, conflictIndex = -1) {
  const req = http.expectOne('/api/appointments/series/preview');
  expect(req.request.method).toBe('POST');
  const count = req.request.body.startsAt.length as number;
  req.flush({
    durationMinutes: 30,
    expectedPrice: 25,
    canCommit,
    slots: Array.from({ length: count }, (_, index) => ({
      index,
      startsAt: req.request.body.startsAt[index],
      endsAt: req.request.body.startsAt[index],
      status: index === conflictIndex ? 'Conflict' : 'Available',
      reason: index === conflictIndex ? 'Horário ocupado' : null,
    })),
  });
  return req;
}

function confirmButton(el: HTMLElement): HTMLButtonElement {
  return Array.from(el.querySelectorAll('button')).find((b) =>
    b.textContent?.includes('Confirmar série'),
  ) as HTMLButtonElement;
}

describe('Marcar série de sessões do pack', () => {
  it('carrega serviços e profissionais e pré-visualiza os horários gerados', async () => {
    const fixture = setup();
    const { http, el } = await openReady(fixture);
    const req = flushPreview(http);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    // Serviço bloqueado pelo pack; 6 sessões por omissão (min(10, 6)).
    const locked = el.querySelector<HTMLInputElement>('input[readonly]');
    expect(locked?.value).toBe('Limpeza');
    expect(req.request.body.patientId).toBe('patient-1');
    expect(req.request.body.serviceId).toBe('svc-1');
    expect(req.request.body.practitionerId).toBe('pr-1');
    expect(req.request.body.startsAt).toHaveLength(6);
    expect(el.textContent).toContain('Confirmar série (6)');
    expect(confirmButton(el).disabled).toBe(false);
    expect(el.textContent).toContain('Disponível');
    http.verify();
    fixture.destroy();
  });

  it('desativa a confirmação quando um horário tem conflito', async () => {
    const fixture = setup();
    const { http, el } = await openReady(fixture);
    flushPreview(http, false, 2);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(el.textContent).toContain('Conflito');
    expect(el.textContent).toContain('Horário ocupado');
    expect(confirmButton(el).disabled).toBe(true);
    http.verify();
    fixture.destroy();
  });

  it('volta a pré-visualizar e a permitir confirmar ao corrigir o horário em conflito', async () => {
    const fixture = setup();
    const { http, el } = await openReady(fixture);
    const firstReq = flushPreview(http, false, 2);
    const originalStart = firstReq.request.body.startsAt[2] as string;
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    fixture.componentInstance['updateSlot'](2, 'date', '2030-01-07');
    fixture.detectChanges();
    const second = http.expectOne('/api/appointments/series/preview');
    expect(second.request.body.startsAt[2]).not.toBe(originalStart);
    second.flush({
      durationMinutes: 30,
      expectedPrice: 25,
      canCommit: true,
      slots: second.request.body.startsAt.map((iso: string, index: number) => ({
        index,
        startsAt: iso,
        endsAt: iso,
        status: 'Available',
        reason: null,
      })),
    });
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(confirmButton(el).disabled).toBe(false);
    http.verify();
    fixture.destroy();
  });

  it('envia Idempotency-Key estável entre tentativas e emite scheduled no sucesso', async () => {
    const fixture = setup();
    const { http } = await openReady(fixture);
    const scheduled: number[] = [];
    fixture.componentInstance.scheduled.subscribe((n) => scheduled.push(n));
    const closed: void[] = [];
    fixture.componentInstance.closed.subscribe(() => closed.push(undefined));

    flushPreview(http);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const first = fixture.componentInstance.submit();
    const req1 = http.expectOne('/api/appointments/series');
    expect(req1.request.method).toBe('POST');
    const key = req1.request.headers.get('Idempotency-Key');
    expect(key).toBeTruthy();
    req1.flush(null, { status: 500, statusText: 'Server Error' });
    await first;
    fixture.detectChanges();

    const second = fixture.componentInstance.submit();
    const req2 = http.expectOne('/api/appointments/series');
    expect(req2.request.headers.get('Idempotency-Key')).toBe(key);
    req2.flush(
      {
        appointments: req2.request.body.startsAt.map((_: string, i: number) => ({
          id: `a${i}`,
        })),
        replayed: false,
      },
      { status: 201, statusText: 'Created' },
    );
    await second;
    fixture.detectChanges();
    await fixture.whenStable();

    expect(scheduled).toEqual([6]);
    expect(closed.length).toBe(1);
    expect(
      TestBed.inject(ToastService)
        .toasts()
        .some((t) => t.message === '6 marcações criadas na agenda.' && t.tone === 'success'),
    ).toBe(true);
    http.verify();
    fixture.destroy();
  });
});
