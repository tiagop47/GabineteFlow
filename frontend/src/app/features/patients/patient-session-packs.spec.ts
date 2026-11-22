import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Session } from '../../core/auth';
import { User } from '../../core/models';
import { PatientSessionPacks } from './patient-session-packs';

function userWith(roles: string[]): User {
  return {
    id: 'user-1',
    name: 'Utilizador de teste',
    roles,
    clinicId: 'clinic-1',
    clinicName: 'Gabinete Central',
    timeZone: 'Europe/Lisbon',
  };
}

function setup(roles: string[]) {
  const session = {
    user: signal<User | null>(userWith(roles)),
    isAdmin: () => roles.includes('Admin'),
    timeZone: () => 'Europe/Lisbon',
  };
  TestBed.configureTestingModule({
    imports: [PatientSessionPacks],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: Session, useValue: session },
    ],
  });
  const fixture = TestBed.createComponent(PatientSessionPacks);
  fixture.componentRef.setInput('patientId', 'patient-1');
  fixture.detectChanges();
  return { fixture, session };
}

const samplePack = {
  id: 'pack-1',
  name: 'Pack 10 sessões',
  serviceId: null,
  serviceName: null,
  grantedSessions: 10,
  consumedSessions: 8,
  remainingSessions: 2,
  status: 'Active',
  purchasedAtUtc: '2026-11-01T10:00:00Z',
  expiresAtUtc: null,
  lowBalance: true,
  version: 3,
  entries: [
    { kind: 'Purchase', delta: 10, balanceAfter: 10, occurredAtUtc: '2026-11-01T10:00:00Z' },
    { kind: 'Consume', delta: -1, balanceAfter: 9, occurredAtUtc: '2026-11-02T10:00:00Z' },
  ],
};

describe('Packs de sessões do paciente', () => {
  it('mostra progresso e badge "A renovar em breve" quando lowBalance', async () => {
    const { fixture } = setup(['Reception']);
    const http = TestBed.inject(HttpTestingController);
    const req = http.expectOne('/api/session-packs/patients/patient-1');
    req.flush([samplePack]);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text).toContain('Sessão 8 de 10 · 2 restante(s)');
    expect(text).toContain('A renovar em breve');
    expect(text).toContain('Qualquer serviço');
    http.verify();
    fixture.destroy();
  });

  it('oculta a ação de ajuste para receção', async () => {
    const { fixture } = setup(['Reception']);
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/session-packs/patients/patient-1').flush([samplePack]);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const buttons = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button'));
    expect(buttons.some((b) => b.textContent?.includes('Ajustar sessões'))).toBe(false);
    http.verify();
    fixture.destroy();
  });

  it('permite a Admin ajustar sessões enviando version', async () => {
    const { fixture } = setup(['Admin']);
    const http = TestBed.inject(HttpTestingController);
    http
      .expectOne('/api/session-packs/patients/patient-1')
      .flush([samplePack, { ...samplePack, id: 'pack-2' }]);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const btn = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button')).find(
      (b) => b.textContent?.includes('Ajustar sessões'),
    )!;
    btn.click();
    fixture.detectChanges();

    fixture.componentInstance.adjustDeltaInput = 2;
    fixture.componentInstance.adjustReasonInput = 'Correção manual';
    fixture.detectChanges();

    const submit = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('button'),
    ).find((b) => b.textContent?.includes('Guardar ajuste'))!;
    submit.click();
    fixture.detectChanges();

    const req = http.expectOne('/api/session-packs/pack-1/adjust');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ delta: 2, reason: 'Correção manual', version: 3 });
    const other = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('button'),
    ).find((button) => button.textContent?.includes('Ajustar sessões'))!;
    expect(other.disabled).toBe(true);
    fixture.componentInstance.startAdjust('pack-2');
    expect(fixture.componentInstance.adjustingId()).toBe('pack-1');
    expect(fixture.componentInstance.adjustReasonInput).toBe('Correção manual');
    req.flush({ ...samplePack, remainingSessions: 4, grantedSessions: 12, version: 4 });
    await fixture.whenStable();
    fixture.detectChanges();

    http.expectOne('/api/session-packs/patients/patient-1').flush([{ ...samplePack, version: 4 }]);
    await fixture.whenStable();
    fixture.detectChanges();

    http.verify();
    fixture.destroy();
  });

  it('trata erro 412 no ajuste', async () => {
    const { fixture } = setup(['Admin']);
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/session-packs/patients/patient-1').flush([samplePack]);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    fixture.componentInstance.startAdjust('pack-1');
    fixture.componentInstance.adjustDeltaInput = 1;
    fixture.componentInstance.adjustReasonInput = 'Motivo válido';
    fixture.detectChanges();

    const promise = fixture.componentInstance.submitAdjust(
      fixture.componentInstance['packs']().find((p) => p.id === 'pack-1')!,
    );
    const req = http.expectOne('/api/session-packs/pack-1/adjust');
    req.flush(null, { status: 412, statusText: 'Conflict' });
    await promise;
    fixture.detectChanges();

    // refresh triggered
    const refreshReq = http.expectOne('/api/session-packs/patients/patient-1');
    refreshReq.flush([samplePack]);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.componentInstance['adjustError']()).toContain('alterado por outra pessoa');
    http.verify();
    fixture.destroy();
  });
});
