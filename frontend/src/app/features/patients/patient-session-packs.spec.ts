import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../../core/auth';
import { User } from '../../core/models';
import { ToastService } from '../../shared/ui/toast';
import { PatientSessionPacks } from './patient-session-packs';

function userWith(roles: string[], capabilities?: string[]): User {
  return {
    id: 'user-1',
    name: 'Utilizador de teste',
    roles,
    clinicId: 'clinic-1',
    clinicName: 'Gabinete Central',
    timeZone: 'Europe/Lisbon',
    capabilities,
  };
}

function setup(roles: string[], capabilities?: string[]) {
  const user = userWith(roles, capabilities);
  const session = {
    user: signal<User | null>(user),
    isAdmin: () => roles.includes('Admin'),
    can: (capability: string) =>
      user.capabilities !== undefined
        ? user.capabilities.includes(capability)
        : roles.includes('Admin') || roles.includes('Reception'),
    timeZone: () => 'Europe/Lisbon',
    contextEpoch: signal(0),
  };
  TestBed.configureTestingModule({
    imports: [PatientSessionPacks],
    providers: [
      provideRouter([]),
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
    { kind: 'Restore', delta: 1, balanceAfter: 10, occurredAtUtc: '2026-11-03T10:00:00Z' },
  ],
};

describe('Packs de sessões do cliente', () => {
  it('mostra progresso, marcador de abertura no histórico e badge "A renovar em breve"', async () => {
    const { fixture } = setup(['Reception']);
    const http = TestBed.inject(HttpTestingController);
    const req = http.expectOne('/api/session-packs/patients/patient-1');
    req.flush([samplePack]);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    const text = el.textContent ?? '';
    expect(text).toContain('Sessão 8 de 10 · 2 restante(s)');
    expect(text).toContain('A renovar em breve');
    expect(text).toContain('Qualquer serviço');
    const summary = el.querySelector('summary')!;
    expect(summary.className).toContain('min-h-10');
    expect(summary.querySelector('gf-icon')).not.toBeNull();
    const restored = Array.from(el.querySelectorAll('details li')).find((entry) =>
      entry.textContent?.includes('Sessão devolvida'),
    );
    expect(restored?.textContent).toContain('+1');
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

  it('confirma o ajuste dentro do próprio cartão do pack ajustado e emite toast', async () => {
    const { fixture } = setup(['Admin']);
    const http = TestBed.inject(HttpTestingController);
    const pack2 = { ...samplePack, id: 'pack-2', name: 'Pack 5 sessões' };
    http.expectOne('/api/session-packs/patients/patient-1').flush([samplePack, pack2]);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    const secondCard = el.querySelector<HTMLElement>('article[data-pack-id="pack-2"]')!;

    Array.from(secondCard.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Ajustar sessões'))!
      .click();
    fixture.detectChanges();

    fixture.componentInstance.adjustDeltaInput = 2;
    fixture.componentInstance.adjustReasonInput = 'Correção manual';
    fixture.detectChanges();

    Array.from(secondCard.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Guardar ajuste'))!
      .click();
    fixture.detectChanges();

    const updated = { ...pack2, grantedSessions: 12, remainingSessions: 4, version: 4 };
    http.expectOne('/api/session-packs/pack-2/adjust').flush(updated);
    await fixture.whenStable();
    fixture.detectChanges();
    http.expectOne('/api/session-packs/patients/patient-1').flush([samplePack, updated]);
    await fixture.whenStable();
    fixture.detectChanges();

    const secondCardAfter = el.querySelector<HTMLElement>('article[data-pack-id="pack-2"]')!;
    const firstCardAfter = el.querySelector<HTMLElement>('article[data-pack-id="pack-1"]')!;
    expect(secondCardAfter.textContent).toContain('Sessões ajustadas. Saldo: 4 de 12.');
    expect(firstCardAfter.textContent).not.toContain('Sessões ajustadas.');
    expect(
      TestBed.inject(ToastService)
        .toasts()
        .some((t) => t.message === 'Sessões ajustadas. Saldo: 4 de 12.' && t.tone === 'success'),
    ).toBe(true);
    http.verify();
    fixture.destroy();
  });

  it('associa erros de validação ao respetivo campo do formulário de ajuste', async () => {
    const { fixture } = setup(['Admin']);
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/session-packs/patients/patient-1').flush([samplePack]);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    Array.from(el.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Ajustar sessões'))!
      .click();
    fixture.detectChanges();

    fixture.componentInstance.adjustDeltaInput = 0;
    fixture.componentInstance.adjustReasonInput = 'ab';
    fixture.detectChanges();

    Array.from(el.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Guardar ajuste'))!
      .click();
    fixture.detectChanges();

    const deltaInput = el.querySelector<HTMLInputElement>('input[name="delta"]')!;
    const reasonInput = el.querySelector<HTMLTextAreaElement>('textarea[name="reason"]')!;
    expect(deltaInput.getAttribute('aria-invalid')).toBe('true');
    expect(deltaInput.getAttribute('aria-describedby')).toBe('adjust-delta-error-pack-1');
    expect(el.querySelector('#adjust-delta-error-pack-1')?.textContent).toContain(
      'inteiro diferente de zero',
    );
    expect(reasonInput.getAttribute('aria-invalid')).toBe('true');
    expect(reasonInput.getAttribute('aria-describedby')).toBe('adjust-reason-error-pack-1');
    expect(el.querySelector('#adjust-reason-error-pack-1')?.textContent).toContain(
      '3 a 300 caracteres',
    );

    http.expectNone('/api/session-packs/pack-1/adjust');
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

  it('mostra uma só ligação «Vender pack» para /vendas?cliente=<id>, no cabeçalho, mesmo sem packs', async () => {
    const { fixture } = setup(['Reception'], ['Patients.Manage', 'Finance.Read']);
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/session-packs/patients/patient-1').flush([]);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    const links = Array.from(el.querySelectorAll<HTMLAnchorElement>('a')).filter(
      (a) => a.textContent?.trim() === 'Vender pack',
    );
    expect(links.length).toBe(1);
    for (const link of links) {
      expect(link.getAttribute('href')).toBe('/vendas?cliente=patient-1');
    }
    expect(el.querySelector('header a[href="/vendas?cliente=patient-1"]')).not.toBeNull();
    expect(el.querySelector('gf-empty-state')?.textContent).toContain('Sem packs de sessões.');
    http.verify();
    fixture.destroy();
  });

  it('mostra «Marcar série» só em packs ativos com sessões e abre o diálogo de série', async () => {
    const { fixture } = setup(['Reception']);
    const http = TestBed.inject(HttpTestingController);
    const exhausted = {
      ...samplePack,
      id: 'pack-2',
      name: 'Pack esgotado',
      status: 'Exhausted',
      remainingSessions: 0,
    };
    http.expectOne('/api/session-packs/patients/patient-1').flush([samplePack, exhausted]);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    const exhaustedCard = el.querySelector<HTMLElement>('article[data-pack-id="pack-2"]')!;
    expect(exhaustedCard.textContent).not.toContain('Marcar série');

    const button = Array.from(el.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Marcar série'),
    )!;
    button.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.componentInstance.seriesPack()?.id).toBe('pack-1');
    expect(fixture.componentInstance.hasUnsavedChanges()).toBe(true);
    const dialog = el.querySelector('gf-pack-series-booking-dialog');
    expect(dialog).not.toBeNull();

    // O diálogo carrega os catálogos ao abrir.
    http.expectOne('/api/services').flush([]);
    http.expectOne('/api/practitioners').flush([]);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    http.verify();
    fixture.destroy();
  });

  it('oculta «Marcar série» sem a capacidade Appointments.Manage', async () => {
    const { fixture } = setup(['Reception'], ['Patients.Manage']);
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/session-packs/patients/patient-1').flush([samplePack]);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    expect(
      Array.from(el.querySelectorAll('button')).some((b) =>
        b.textContent?.includes('Marcar série'),
      ),
    ).toBe(false);
    http.verify();
    fixture.destroy();
  });

  it('emite appointmentsScheduled e recarrega os packs', async () => {
    const { fixture } = setup(['Reception']);
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/session-packs/patients/patient-1').flush([samplePack]);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const emitted: void[] = [];
    fixture.componentInstance.appointmentsScheduled.subscribe(() => emitted.push(undefined));
    fixture.componentInstance.onSeriesScheduled();
    fixture.detectChanges();

    expect(emitted).toHaveLength(1);
    expect(fixture.componentInstance.seriesPack()).toBeNull();
    http.expectOne('/api/session-packs/patients/patient-1').flush([samplePack]);
    await fixture.whenStable();
    fixture.detectChanges();
    http.verify();
    fixture.destroy();
  });

  it('oculta «Marcar série» para clientes inativos', async () => {
    const { fixture } = setup(['Admin']);
    fixture.componentRef.setInput('patient', {
      id: 'patient-1',
      name: 'Cliente Arquivado',
      email: null,
      phone: null,
      taxNumber: null,
      active: false,
    });
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/session-packs/patients/patient-1').flush([samplePack]);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    expect(
      Array.from(el.querySelectorAll('button')).some((b) =>
        b.textContent?.includes('Marcar série'),
      ),
    ).toBe(false);
    http.verify();
    fixture.destroy();
  });

  it('oculta «Vender pack» para utilizadores sem permissão de vendas e para clientes inativos', async () => {
    const { fixture } = setup(['Reception'], ['Patients.Manage']);
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/session-packs/patients/patient-1').flush([]);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('a[href^="/vendas"]')).toBeNull();
    http.verify();
    fixture.destroy();

    TestBed.resetTestingModule();
    const inactive = setup(['Admin'], ['Patients.Manage', 'Finance.Read']);
    inactive.fixture.componentRef.setInput('patient', {
      id: 'patient-1',
      name: 'Cliente Arquivado',
      email: null,
      phone: null,
      taxNumber: null,
      active: false,
    });
    inactive.fixture.detectChanges();
    const http2 = TestBed.inject(HttpTestingController);
    http2.expectOne('/api/session-packs/patients/patient-1').flush([]);
    inactive.fixture.detectChanges();
    await inactive.fixture.whenStable();
    inactive.fixture.detectChanges();
    expect(
      (inactive.fixture.nativeElement as HTMLElement).querySelector('a[href^="/vendas"]'),
    ).toBeNull();
    http2.verify();
    inactive.fixture.destroy();
  });
});
