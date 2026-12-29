import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { Session } from '../../core/auth';
import { Patient } from '../../core/models';
import { SigningHandoff } from '../signing/signing-handoff';
import { PatientSignatures } from './patient-signatures';

describe('PatientSignatures', () => {
  let http: HttpTestingController;
  let session: Session;
  let handoff: SigningHandoff;
  let router: Router;

  const patient: Patient = {
    id: 'pat-1',
    name: 'Beatriz Costa',
    email: 'beatriz@example.com',
    phone: '+351910000000',
    taxNumber: null,
    active: true,
  };

  let originalShowModal: PropertyDescriptor | undefined;
  let originalClose: PropertyDescriptor | undefined;

  beforeEach(() => {
    originalShowModal = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'showModal');
    originalClose = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'close');
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
      configurable: true,
      value(this: HTMLDialogElement) {
        this.setAttribute('open', '');
      },
    });
    Object.defineProperty(HTMLDialogElement.prototype, 'close', {
      configurable: true,
      value(this: HTMLDialogElement) {
        this.removeAttribute('open');
      },
    });
    TestBed.configureTestingModule({
      imports: [PatientSignatures],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    session = TestBed.inject(Session);
    handoff = TestBed.inject(SigningHandoff);
    router = TestBed.inject(Router);
  });

  afterEach(() => {
    http.verify();
    handoff.clearAll();
    if (originalShowModal) {
      Object.defineProperty(HTMLDialogElement.prototype, 'showModal', originalShowModal);
    } else {
      Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
    }
    if (originalClose) {
      Object.defineProperty(HTMLDialogElement.prototype, 'close', originalClose);
    } else {
      Reflect.deleteProperty(HTMLDialogElement.prototype, 'close');
    }
  });

  it('lets reception create a signing request with current user as default witness and stages secret in memory', async () => {
    const navSpy = vi.spyOn(router, 'navigate').mockResolvedValue(true);
    session.user.set({
      id: 'u-rec',
      name: 'Sofia Receção',
      roles: ['Reception'],
      clinicId: 'c-1',
      clinicName: 'Clínica Sol',
      timeZone: 'Europe/Lisbon',
      staffMemberId: 'staff-rec-1',
    });

    const fixture = TestBed.createComponent(PatientSignatures);
    fixture.componentRef.setInput('patient', patient);
    fixture.detectChanges();

    http.expectOne('/api/documents/signing-requests?patientId=pat-1').flush([]);
    fixture.detectChanges();

    const collectBtn = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((b) => b.textContent?.includes('Recolher assinatura RGPD'))!;
    expect(collectBtn).toBeTruthy();
    collectBtn.click();
    fixture.detectChanges();

    const select = fixture.nativeElement.querySelector('select') as HTMLSelectElement;
    expect(select.value).toBe('staff-rec-1');

    const form = fixture.nativeElement.querySelector('form') as HTMLFormElement;
    form.dispatchEvent(new Event('submit'));
    fixture.detectChanges();

    const createReq = http.expectOne('/api/documents/signing-requests');
    expect(createReq.request.method).toBe('POST');
    expect(createReq.request.body).toEqual({
      patientId: 'pat-1',
      witnessStaffMemberId: 'staff-rec-1',
    });
    createReq.flush({
      requestId: 'req-42',
      accessSecret: 'mem-secret-42',
      expiresAtUtc: '2026-11-25T16:00:00Z',
    });

    await fixture.whenStable();
    expect(handoff.returnUrl()).toBe('/pacientes/pat-1');
    expect(handoff.consume()).toEqual({
      requestId: 'req-42',
      accessSecret: 'mem-secret-42',
    });
    expect(navSpy).toHaveBeenCalledWith(['/assinar']);
    fixture.destroy();
  });

  it('só cancela o pedido de assinatura depois de confirmar no diálogo', async () => {
    session.user.set({
      id: 'u-rec',
      name: 'Receção fictícia',
      roles: ['Reception'],
      clinicId: 'c-1',
      clinicName: 'Gabinete fictício',
      timeZone: 'Europe/Lisbon',
    });
    const fixture = TestBed.createComponent(PatientSignatures);
    fixture.componentRef.setInput('patient', patient);
    fixture.detectChanges();
    const list = '/api/documents/signing-requests?patientId=pat-1';
    const cancel = '/api/documents/signing-requests/req-pendente/cancel';
    http.expectOne(list).flush([
      {
        id: 'req-pendente',
        status: 'Pending',
        createdAtUtc: '2026-11-25T10:00:00Z',
        expiresAtUtc: '2026-11-25T16:00:00Z',
      },
    ]);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const button = (parent: ParentNode, label: string) =>
      Array.from(parent.querySelectorAll('button')).find(
        (item) => item.textContent?.trim() === label,
      )!;
    button(root, 'Cancelar pedido').click();
    fixture.detectChanges();
    http.expectNone(cancel);
    const dialog = root.querySelector('dialog')!;
    expect(dialog.textContent).toContain('Cancelar pedido de assinatura?');
    button(dialog, 'Manter pedido').click();
    fixture.detectChanges();
    http.expectNone(cancel);
    button(root, 'Cancelar pedido').click();
    fixture.detectChanges();
    button(root.querySelector('dialog')!, 'Cancelar pedido').click();
    http.expectOne({ method: 'POST', url: cancel }).flush(null);
    await fixture.whenStable();
    fixture.detectChanges();
    http.expectOne(list).flush([]);
    fixture.detectChanges();
    expect(root.querySelector('dialog')).toBeNull();
    fixture.destroy();
  });

  it('shows «Ver cópia / PDF» only for leaders and hides the section for practitioners', () => {
    session.user.set({
      id: 'u-admin',
      name: 'Líder',
      roles: ['Admin'],
      organizationRole: 'Leader',
      clinicId: 'c-1',
      clinicName: 'Clínica Sol',
      timeZone: 'Europe/Lisbon',
      staffMemberId: 'staff-admin',
    });

    const fixture = TestBed.createComponent(PatientSignatures);
    fixture.componentRef.setInput('patient', patient);
    fixture.detectChanges();

    http.expectOne('/api/documents/signing-requests?patientId=pat-1').flush([
      {
        id: 'req-1',
        patientId: 'pat-1',
        kind: 'RgpdMarketingConsent',
        status: 'Signed',
        statusReason: null,
        templateRevision: 1,
        title: 'Consentimento RGPD',
        createdAtUtc: '2026-11-25T10:00:00Z',
        expiresAtUtc: '2026-11-25T10:15:00Z',
        witnessStaffMemberId: 'staff-admin',
        signedDocumentId: 'doc-1',
        closedAtUtc: '2026-11-25T10:05:00Z',
      },
    ]);
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('Assinado');
    expect(fixture.nativeElement.textContent).toContain('Ver cópia / PDF');

    // Practitioner must not see the section or trigger any HTTP request.
    session.user.set({
      id: 'u-prac',
      name: 'Profissional',
      roles: ['Practitioner'],
      clinicId: 'c-1',
      clinicName: 'Clínica Sol',
      timeZone: 'Europe/Lisbon',
    });
    const pracFixture = TestBed.createComponent(PatientSignatures);
    pracFixture.componentRef.setInput('patient', patient);
    pracFixture.detectChanges();
    expect(pracFixture.nativeElement.textContent?.trim()).toBe('');
  });

  it('shows retry action when loading the signed copy fails and reloads on retry', async () => {
    session.user.set({
      id: 'u-admin',
      name: 'Líder',
      roles: ['Admin'],
      organizationRole: 'Leader',
      clinicId: 'c-1',
      clinicName: 'Clínica Sol',
      timeZone: 'Europe/Lisbon',
      staffMemberId: 'staff-admin',
    });

    const fixture = TestBed.createComponent(PatientSignatures);
    fixture.componentRef.setInput('patient', patient);
    fixture.detectChanges();

    http.expectOne('/api/documents/signing-requests?patientId=pat-1').flush([
      {
        id: 'req-1',
        patientId: 'pat-1',
        kind: 'RgpdMarketingConsent',
        status: 'Signed',
        statusReason: null,
        templateRevision: 1,
        title: 'Consentimento RGPD',
        createdAtUtc: '2026-11-25T10:00:00Z',
        expiresAtUtc: '2026-11-25T10:15:00Z',
        witnessStaffMemberId: 'staff-admin',
        signedDocumentId: 'doc-1',
        closedAtUtc: '2026-11-25T10:05:00Z',
      },
    ]);
    fixture.detectChanges();

    const copyBtn = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((b) => b.textContent?.includes('Ver cópia / PDF'))!;
    copyBtn.click();
    fixture.detectChanges();

    // Browser printing is isolated while the copy loads and after it fails.
    expect(document.documentElement.classList.contains('gf-print-isolated')).toBe(true);
    http.expectOne('/api/documents/doc-1/copy').flush('erro', { status: 500, statusText: 'Erro' });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(document.documentElement.classList.contains('gf-print-isolated')).toBe(true);

    const dialog = fixture.nativeElement.querySelector('gf-dialog') as HTMLElement;
    expect(dialog.querySelector('gf-alert')?.textContent).toBeTruthy();
    const retryBtn = Array.from(dialog.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Tentar novamente'),
    )!;
    expect(retryBtn).toBeTruthy();

    retryBtn.click();
    fixture.detectChanges();

    http.expectOne('/api/documents/doc-1/copy').flush({
      formatVersion: 1,
      signedDocumentId: 'doc-1',
      signingRequestId: 'req-1',
      kind: 'RgpdMarketingConsent',
      templateKey: 'rgpd-marketing',
      templateRevision: 1,
      rendererVersion: 1,
      title: 'Consentimento RGPD',
      documentText: 'Texto assinado.',
      documentSha256: 'a'.repeat(64),
      options: { promotionalSms: true, promotionalEmail: false },
      signerName: 'Beatriz Costa',
      strokeFormatVersion: 1,
      strokes: [
        [
          [100, 100],
          [400, 400],
        ],
      ],
      signedAtUtc: '2026-11-25T10:05:00Z',
      witnessStaffMemberId: 'staff-admin',
      clinicId: 'c-1',
      clinicName: 'Clínica Sol',
    });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(dialog.textContent).toContain('Texto assinado.');
    fixture.destroy();
    expect(document.documentElement.classList.contains('gf-print-isolated')).toBe(false);
  });

  it('shows error and retry action when loading team witnesses fails', async () => {
    session.user.set({
      id: 'u-admin',
      name: 'Líder',
      roles: ['Admin'],
      organizationRole: 'Leader',
      capabilities: ['Team.Manage'],
      clinicId: 'c-1',
      clinicName: 'Clínica Sol',
      timeZone: 'Europe/Lisbon',
      staffMemberId: null,
    });

    const fixture = TestBed.createComponent(PatientSignatures);
    fixture.componentRef.setInput('patient', patient);
    fixture.detectChanges();

    http.expectOne('/api/documents/signing-requests?patientId=pat-1').flush([]);
    fixture.detectChanges();

    const collectBtn = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((b) => b.textContent?.includes('Recolher assinatura RGPD'))!;
    collectBtn.click();
    fixture.detectChanges();

    http
      .expectOne((req) => req.url.startsWith('/api/team/members'))
      .flush('erro', { status: 500, statusText: 'Erro' });
    await fixture.whenStable();
    fixture.detectChanges();

    const dialog = fixture.nativeElement.querySelector('gf-dialog') as HTMLElement;
    expect(dialog.querySelector('gf-alert')?.getAttribute('tone')).toBe('danger');
    const retryBtn = Array.from(dialog.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Tentar novamente'),
    )!;
    expect(retryBtn).toBeTruthy();

    retryBtn.click();
    fixture.detectChanges();

    http
      .expectOne((req) => req.url.startsWith('/api/team/members'))
      .flush({
        items: [
          {
            id: 'staff-1',
            userId: 'u-1',
            name: 'Carla Receção',
            username: 'carla',
            email: 'carla@example.com',
            emailConfirmed: true,
            active: true,
            assignments: [{ establishmentId: 'c-1', active: true }],
          },
        ],
        page: 1,
        pageSize: 20,
        totalCount: 1,
        totalPages: 1,
      });
    await fixture.whenStable();
    fixture.detectChanges();

    const select = dialog.querySelector('select') as HTMLSelectElement;
    expect(select.value).toBe('staff-1');
    fixture.destroy();
  });

  it('shows the selected witness even when it is not the first option rendered with it', () => {
    session.user.set({
      id: 'u-rec',
      name: 'Sofia Receção',
      roles: ['Reception'],
      clinicId: 'c-1',
      clinicName: 'Clínica Sol',
      timeZone: 'Europe/Lisbon',
    });
    const fixture = TestBed.createComponent(PatientSignatures);
    fixture.componentRef.setInput('patient', patient);
    fixture.detectChanges();
    http.expectOne('/api/documents/signing-requests?patientId=pat-1').flush([]);
    const component = fixture.componentInstance;
    component['collectDialogOpen'].set(true);
    fixture.detectChanges();

    // Options and selection arrive in the same render, as after loading the team.
    component['witnessOptions'].set([
      { id: 'staff-1', name: 'Carla' },
      { id: 'staff-2', name: 'Rui' },
    ]);
    component['selectedWitnessId'].set('staff-2');
    fixture.detectChanges();

    const select = fixture.nativeElement.querySelector('gf-dialog select') as HTMLSelectElement;
    expect(select.value).toBe('staff-2');
    fixture.destroy();
  });

  it('requires inline PIN setup before starting when current user hasSigningPin is false', async () => {
    session.user.set({
      id: 'u-rec',
      name: 'Sofia Receção',
      roles: ['Reception'],
      clinicId: 'c-1',
      clinicName: 'Clínica Sol',
      timeZone: 'Europe/Lisbon',
      staffMemberId: 'staff-rec-1',
      hasSigningPin: false,
    });

    const fixture = TestBed.createComponent(PatientSignatures);
    fixture.componentRef.setInput('patient', patient);
    fixture.detectChanges();
    http.expectOne('/api/documents/signing-requests?patientId=pat-1').flush([]);
    fixture.detectChanges();

    const collectBtn = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((b) => b.textContent?.includes('Recolher assinatura RGPD'))!;
    collectBtn.click();
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    expect(el.textContent).toContain('Ainda não tem um PIN de assinatura definido');
    const startBtn = Array.from(el.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Iniciar no tablet'),
    ) as HTMLButtonElement;
    expect(startBtn.disabled).toBe(true);

    const inputs = Array.from(
      el.querySelectorAll('input[type="password"]') as NodeListOf<HTMLInputElement>,
    );
    inputs[0].value = '2468';
    inputs[0].dispatchEvent(new Event('input'));
    inputs[1].value = '2468';
    inputs[1].dispatchEvent(new Event('input'));
    fixture.detectChanges();

    const savePinBtn = Array.from(el.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Guardar PIN'),
    ) as HTMLButtonElement;
    savePinBtn.click();
    fixture.detectChanges();

    const pinReq = http.expectOne('/api/team/members/staff-rec-1/pin');
    expect(pinReq.request.method).toBe('PUT');
    expect(pinReq.request.body).toEqual({ pin: '2468' });
    pinReq.flush(null);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(session.user()?.hasSigningPin).toBe(true);
    expect(startBtn.disabled).toBe(false);
    fixture.destroy();
  });

  describe('startSigning em voo', () => {
    function renderWithPendingRequest() {
      session.user.set({
        id: 'u-rec',
        name: 'Sofia Receção',
        roles: ['Reception'],
        clinicId: 'c-1',
        clinicName: 'Clínica Sol',
        timeZone: 'Europe/Lisbon',
        staffMemberId: 'staff-rec-1',
      });
      const fixture = TestBed.createComponent(PatientSignatures);
      fixture.componentRef.setInput('patient', patient);
      fixture.detectChanges();
      http.expectOne('/api/documents/signing-requests?patientId=pat-1').flush([]);
      fixture.detectChanges();

      const collectBtn = Array.from(
        fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
      ).find((b) => b.textContent?.includes('Recolher assinatura RGPD'))!;
      collectBtn.click();
      fixture.detectChanges();

      const form = fixture.nativeElement.querySelector('form') as HTMLFormElement;
      form.dispatchEvent(new Event('submit'));
      fixture.detectChanges();

      const pending = http.expectOne('/api/documents/signing-requests');
      expect(pending.request.method).toBe('POST');
      return { fixture, pending };
    }

    const createdResponse = {
      requestId: 'req-42',
      accessSecret: 'mem-secret-42',
      expiresAtUtc: '2026-11-25T16:00:00Z',
    };

    it('não reencaminha nem faz stage se o contexto mudar durante createSigningRequest', async () => {
      const navSpy = vi.spyOn(router, 'navigate').mockResolvedValue(true);
      const stageSpy = vi.spyOn(handoff, 'stage');
      const { fixture, pending } = renderWithPendingRequest();

      session.bumpContextEpoch();
      pending.flush(createdResponse);
      await fixture.whenStable();

      expect(stageSpy).not.toHaveBeenCalled();
      expect(navSpy).not.toHaveBeenCalled();
      expect(handoff.consume()).toBeNull();
      fixture.destroy();
    });

    it('não reencaminha nem faz stage se o paciente mudar durante createSigningRequest', async () => {
      const navSpy = vi.spyOn(router, 'navigate').mockResolvedValue(true);
      const stageSpy = vi.spyOn(handoff, 'stage');
      const { fixture, pending } = renderWithPendingRequest();

      fixture.componentRef.setInput('patient', { ...patient, id: 'pat-2' });
      fixture.detectChanges();
      http.expectOne('/api/documents/signing-requests?patientId=pat-2').flush([]);
      pending.flush(createdResponse);
      await fixture.whenStable();

      expect(stageSpy).not.toHaveBeenCalled();
      expect(navSpy).not.toHaveBeenCalled();
      expect(handoff.consume()).toBeNull();
      fixture.destroy();
    });

    it('não reencaminha nem faz stage se o componente for destruído durante createSigningRequest', async () => {
      const navSpy = vi.spyOn(router, 'navigate').mockResolvedValue(true);
      const stageSpy = vi.spyOn(handoff, 'stage');
      const { fixture, pending } = renderWithPendingRequest();

      fixture.destroy();
      pending.flush(createdResponse);
      await new Promise((resolve) => setTimeout(resolve, 0));

      expect(stageSpy).not.toHaveBeenCalled();
      expect(navSpy).not.toHaveBeenCalled();
      expect(handoff.consume()).toBeNull();
    });

    it('limpa o SigningHandoff e recarrega a lista quando o canDeactivate cancela a navegação', async () => {
      const navSpy = vi.spyOn(router, 'navigate').mockResolvedValue(false);
      const { fixture, pending } = renderWithPendingRequest();

      pending.flush(createdResponse);
      await new Promise((resolve) => setTimeout(resolve, 0));
      fixture.detectChanges();

      expect(navSpy).toHaveBeenCalledWith(['/assinar']);
      expect(handoff.returnUrl()).toBeNull();
      expect(handoff.consume()).toBeNull();
      http.expectOne('/api/documents/signing-requests?patientId=pat-1').flush([]);
      fixture.destroy();
    });
  });

  it('ignora a cópia assinada que chega depois de trocar de paciente', async () => {
    session.user.set({
      id: 'u-admin',
      name: 'Líder',
      roles: ['Admin'],
      organizationRole: 'Leader',
      clinicId: 'c-1',
      clinicName: 'Clínica Sol',
      timeZone: 'Europe/Lisbon',
      staffMemberId: 'staff-admin',
    });

    const fixture = TestBed.createComponent(PatientSignatures);
    fixture.componentRef.setInput('patient', patient);
    fixture.detectChanges();
    http.expectOne('/api/documents/signing-requests?patientId=pat-1').flush([
      {
        id: 'req-1',
        patientId: 'pat-1',
        kind: 'RgpdMarketingConsent',
        status: 'Signed',
        statusReason: null,
        templateRevision: 1,
        title: 'Consentimento RGPD',
        createdAtUtc: '2026-11-25T10:00:00Z',
        expiresAtUtc: '2026-11-25T10:15:00Z',
        witnessStaffMemberId: 'staff-admin',
        signedDocumentId: 'doc-1',
        closedAtUtc: '2026-11-25T10:05:00Z',
      },
    ]);
    fixture.detectChanges();

    const copyBtn = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((b) => b.textContent?.includes('Ver cópia / PDF'))!;
    copyBtn.click();
    fixture.detectChanges();
    const copyReq = http.expectOne('/api/documents/doc-1/copy');

    fixture.componentRef.setInput('patient', { ...patient, id: 'pat-2' });
    fixture.detectChanges();
    http.expectOne('/api/documents/signing-requests?patientId=pat-2').flush([]);

    copyReq.flush({
      formatVersion: 1,
      signedDocumentId: 'doc-1',
      signingRequestId: 'req-1',
      kind: 'RgpdMarketingConsent',
      templateKey: 'rgpd-marketing',
      templateRevision: 1,
      rendererVersion: 1,
      title: 'Consentimento RGPD',
      documentText: 'Texto confidencial do paciente A.',
      documentSha256: 'a'.repeat(64),
      options: { promotionalSms: true, promotionalEmail: false },
      signerName: 'Beatriz Costa',
      strokeFormatVersion: 1,
      strokes: [
        [
          [100, 100],
          [400, 400],
        ],
      ],
      signedAtUtc: '2026-11-25T10:05:00Z',
      witnessStaffMemberId: 'staff-admin',
      clinicId: 'c-1',
      clinicName: 'Clínica Sol',
    });
    await fixture.whenStable();
    fixture.detectChanges();

    const component = fixture.componentInstance as unknown as {
      activeCopy: () => unknown;
      copyError: () => string;
      copyLoading: () => boolean;
    };
    expect(component.activeCopy()).toBeNull();
    expect(component.copyError()).toBe('');
    expect(component.copyLoading()).toBe(false);
    expect(fixture.nativeElement.textContent).not.toContain('Texto confidencial do paciente A.');
    fixture.destroy();
  });
});
