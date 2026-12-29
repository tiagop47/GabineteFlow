import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Session } from '../../core/auth';
import { User } from '../../core/models';
import { PatientPrivacy } from './patient-privacy';

function adminUser(roles: string[] = ['Admin']): User {
  return {
    id: 'user-1',
    name: 'Admin Teste',
    roles,
    clinicId: 'clinic-1',
    clinicName: 'Gabinete Central',
    timeZone: 'Europe/Lisbon',
  };
}

function setup(options?: { withSession?: boolean }) {
  const user = signal<User | null>(adminUser(['Admin']));
  const session = {
    user,
    isAdmin: () => user()?.roles.includes('Admin') ?? false,
  };
  TestBed.configureTestingModule({
    imports: [PatientPrivacy],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      ...(options?.withSession ? [{ provide: Session, useValue: session }] : []),
    ],
  });
  const fixture = TestBed.createComponent(PatientPrivacy);
  fixture.componentRef.setInput('patient', {
    id: 'p1',
    name: 'Ana',
    email: null,
    phone: null,
    taxNumber: null,
    active: true,
    version: 4,
  });
  fixture.detectChanges();
  return { fixture, page: fixture.nativeElement as HTMLElement, user };
}

function button(root: ParentNode, text: string): HTMLButtonElement | undefined {
  return Array.from(root.querySelectorAll<HTMLButtonElement>('button')).find((b) =>
    b.textContent?.includes(text),
  );
}

const basePreferences = {
  transactionalSmsAllowed: true,
  transactionalEmailAllowed: true,
  birthdaySmsAllowed: true,
  promotionalSmsConsent: false,
  promotionalEmailConsent: false,
  updatedAt: null,
  updatedBy: null,
  version: 1,
};

describe('Direitos RGPD do cliente', () => {
  it('anonimizar exige confirmação e envia o nome escrito e a versão carregada', async () => {
    const { fixture, page } = setup();
    const http = TestBed.inject(HttpTestingController);
    expect(page.textContent).not.toContain('Confirmar anonimização');

    button(page, 'Anonimizar cliente')!.click();
    fixture.detectChanges();

    const anonymized = vi.fn();
    fixture.componentInstance.anonymized.subscribe(anonymized);
    const input = page.querySelector<HTMLInputElement>('input[autocomplete="off"]')!;
    input.value = 'Ana';
    button(page, 'Confirmar anonimização')!.click();

    const request = http.expectOne('/api/patients/p1/anonymize');
    expect(request.request.body).toEqual({ confirmName: 'Ana', version: 4 });
    request.flush(null);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(anonymized).toHaveBeenCalledWith('p1');
    http.verify();
    fixture.destroy();
  });

  it('impede repetir anonimização após fechar a confirmação depois de um erro de rede', async () => {
    const { fixture, page } = setup();
    const http = TestBed.inject(HttpTestingController);

    button(page, 'Anonimizar cliente')!.click();
    fixture.detectChanges();
    const input = page.querySelector<HTMLInputElement>('input[autocomplete="off"]')!;
    input.value = 'Ana';
    button(page, 'Confirmar anonimização')!.click();
    fixture.detectChanges();

    http
      .expectOne({ method: 'POST', url: '/api/patients/p1/anonymize' })
      .error(new ProgressEvent('error'));
    await fixture.whenStable();
    fixture.detectChanges();

    const rgpd = page.querySelector('section[aria-labelledby="privacy-title"]')!;
    expect(rgpd.querySelector('[role="alert"]')).not.toBeNull();
    expect(button(rgpd, 'Tentar novamente')).toBeUndefined();

    // Closing confirmation via the toggle clears the error and invalidates the confirmation.
    button(rgpd, 'Anonimizar cliente')!.click();
    fixture.detectChanges();

    expect(rgpd.querySelector('[role="alert"]')).toBeNull();
    expect(button(rgpd, 'Confirmar anonimização')).toBeUndefined();
    expect(button(rgpd, 'Tentar novamente')).toBeUndefined();

    // Reopening starts with a blank input and sends no request by itself.
    button(rgpd, 'Anonimizar cliente')!.click();
    fixture.detectChanges();
    expect(page.querySelector<HTMLInputElement>('input[autocomplete="off"]')!.value).toBe('');
    http.expectNone('/api/patients/p1/anonymize');
    http.verify();
    fixture.destroy();
  });

  it('limpa o erro e não repete GET de exportação depois de cancelar', async () => {
    const { fixture, page } = setup();
    const http = TestBed.inject(HttpTestingController);

    button(page, 'Exportar dados')!.click();
    fixture.detectChanges();
    button(page, 'Descarregar')!.click();
    http
      .expectOne('/api/patients/p1/export')
      .flush(new Blob(['erro']), { status: 500, statusText: 'Erro' });
    await fixture.whenStable();
    fixture.detectChanges();

    const rgpd = page.querySelector('section[aria-labelledby="privacy-title"]')!;
    expect(rgpd.querySelector('[role="alert"]')).not.toBeNull();
    expect(button(rgpd, 'Tentar novamente')).toBeDefined();
    expect(page.textContent).toContain('Descarregar agora?');

    button(rgpd, 'Cancelar')!.click();
    fixture.detectChanges();

    expect(rgpd.querySelector('[role="alert"]')).toBeNull();
    expect(button(rgpd, 'Tentar novamente')).toBeUndefined();
    expect(page.textContent).not.toContain('Descarregar agora?');
    http.expectNone('/api/patients/p1/export');
    http.verify();
    fixture.destroy();
  });

  it('pede confirmação antes de exportar, transfere o ficheiro real e expõe link explícito', async () => {
    const createObjectURL = vi.fn<(blob: Blob) => string>(() => 'blob:patient-export');
    const revokeObjectURL = vi.fn();
    vi.stubGlobal('URL', { ...URL, createObjectURL, revokeObjectURL });
    const clickSpy = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});

    try {
      const { fixture, page } = setup();
      const http = TestBed.inject(HttpTestingController);

      button(page, 'Exportar dados')!.click();
      fixture.detectChanges();
      expect(http.match('/api/patients/p1/export').length).toBe(0);
      expect(page.textContent).toContain('Descarregar agora?');

      button(page, 'Descarregar')!.click();
      const request = http.expectOne('/api/patients/p1/export');
      const payload = JSON.stringify({ id: 'p1', name: 'Ana Teste' });
      request.flush(new Blob([payload], { type: 'application/json' }));
      await fixture.whenStable();
      fixture.detectChanges();

      // One URL backs the persistent «Descarregar ficheiro» link; downloadBlob creates its own.
      expect(createObjectURL).toHaveBeenCalledTimes(2);
      const exportedBlob = createObjectURL.mock.calls[0][0];
      expect(exportedBlob.size).toBe(payload.length);
      expect(exportedBlob.type).toBe('application/json');
      expect(clickSpy).toHaveBeenCalledOnce();
      expect(page.textContent).toContain('Transferência iniciada.');
      expect(page.textContent).not.toContain('Descarregar agora?');
      const downloadLink = page.querySelector<HTMLAnchorElement>('a[download="cliente-p1.json"]');
      expect(downloadLink).not.toBeNull();
      expect(downloadLink?.getAttribute('href')).toBe('blob:patient-export');

      http.verify();
      fixture.destroy();
      expect(revokeObjectURL).toHaveBeenCalledWith('blob:patient-export');
    } finally {
      clickSpy.mockRestore();
      vi.unstubAllGlobals();
    }
  });

  it('cancela a exportação e não descarrega se o administrador sair da ficha ou perder o papel', async () => {
    const createObjectURL = vi.fn<(blob: Blob) => string>(() => 'blob:late');
    const revokeObjectURL = vi.fn();
    vi.stubGlobal('URL', { ...URL, createObjectURL, revokeObjectURL });
    const clickSpy = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});

    try {
      const { fixture, page, user } = setup({ withSession: true });
      const http = TestBed.inject(HttpTestingController);

      // 1) Losing Admin role while export is in-flight cancels the request.
      button(page, 'Exportar dados')!.click();
      fixture.detectChanges();
      button(page, 'Descarregar')!.click();
      const reqRoleLoss = http.expectOne('/api/patients/p1/export');
      user.set(adminUser(['Reception']));
      fixture.detectChanges();
      expect(reqRoleLoss.cancelled).toBe(true);

      // 2) Leaving the patient (switching to p2) while export is in-flight cancels the request.
      user.set(adminUser(['Admin']));
      fixture.detectChanges();
      button(page, 'Exportar dados')!.click();
      fixture.detectChanges();
      button(page, 'Descarregar')!.click();
      const reqPatientSwitch = http.expectOne('/api/patients/p1/export');
      fixture.componentRef.setInput('patient', {
        id: 'p2',
        name: 'Bruno',
        email: null,
        phone: null,
        taxNumber: null,
        active: true,
        version: 1,
      });
      fixture.detectChanges();
      expect(reqPatientSwitch.cancelled).toBe(true);

      // 3) Destroying the component while export is in-flight cancels the request.
      button(page, 'Exportar dados')!.click();
      fixture.detectChanges();
      button(page, 'Descarregar')!.click();
      const reqDestroy = http.expectOne('/api/patients/p2/export');
      fixture.destroy();
      expect(reqDestroy.cancelled).toBe(true);

      expect(createObjectURL).not.toHaveBeenCalled();
      expect(clickSpy).not.toHaveBeenCalled();
      http.verify();
    } finally {
      clickSpy.mockRestore();
      vi.unstubAllGlobals();
    }
  });

  it('mostra o erro das preferências na própria secção e repete a leitura ao tentar novamente', async () => {
    const { fixture, page } = setup();
    const http = TestBed.inject(HttpTestingController);
    const url = '/api/patients/p1/communication-preferences';

    button(page, 'Consultar preferências')!.click();
    http.expectOne({ method: 'GET', url }).flush('erro', { status: 500, statusText: 'Erro' });
    await fixture.whenStable();
    fixture.detectChanges();

    const first = page.querySelector(
      'section[aria-labelledby="communications-preferences-title"]',
    )!;
    expect(first.querySelector('[role="alert"]')).not.toBeNull();
    const rgpd = page.querySelector('section[aria-labelledby="privacy-title"]')!;
    expect(rgpd.querySelector('[role="alert"]')).toBeNull();

    button(first, 'Tentar novamente')!.click();
    http.expectOne({ method: 'GET', url }).flush(basePreferences);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.textContent).toContain('Permitir SMS sobre marcações');
    expect(first.querySelector('[role="alert"]')).toBeNull();
    http.verify();
    fixture.destroy();
  });

  it('preserva o rascunho local em conflito 412, mostra a revogação concorrente e guarda com a nova versão', async () => {
    const { fixture, page } = setup();
    const http = TestBed.inject(HttpTestingController);
    const url = '/api/patients/p1/communication-preferences';

    button(page, 'Consultar preferências')!.click();
    http.expectOne({ method: 'GET', url }).flush(basePreferences);
    await fixture.whenStable();
    fixture.detectChanges();

    // User changes promotional SMS consent locally.
    const promoCheckbox = page.querySelector<HTMLInputElement>('input[name="promotionalSms"]')!;
    promoCheckbox.click();
    fixture.detectChanges();
    expect(promoCheckbox.checked).toBe(true);

    // PUT fails with 412 because someone concurrently revoked transactional SMS on version 2.
    button(page, 'Guardar preferências')!.click();
    const put1 = http.expectOne({ method: 'PUT', url });
    expect(put1.request.body.version).toBe(1);
    expect(put1.request.body.promotionalSmsConsent).toBe(true);
    put1.flush(null, { status: 412, statusText: 'Precondition Failed' });
    fixture.detectChanges();

    // Component immediately fetches latest server version without discarding user draft.
    const reload = http.expectOne({ method: 'GET', url });
    reload.flush({
      ...basePreferences,
      transactionalSmsAllowed: false,
      promotionalSmsConsent: false,
      version: 2,
    });
    await fixture.whenStable();
    fixture.detectChanges();

    const form = page.querySelector('form')!;
    expect(form.querySelector('[role="alert"]')?.textContent).toContain(
      'alterado por outra pessoa',
    );
    // User's local draft checkbox is still preserved.
    expect(page.querySelector<HTMLInputElement>('input[name="promotionalSms"]')!.checked).toBe(
      true,
    );
    // Latest server decision (concurrent revocation) is visible for review.
    const summary = form.querySelector('[data-testid="preferences-conflict-summary"]')!;
    expect(summary.textContent).toContain('SMS sobre marcações:');
    expect(summary.textContent).toContain('Recusado');

    // Saving again sends the refreshed version (2) rather than looping 412 with version 1.
    button(form, 'Guardar preferências')!.click();
    const put2 = http.expectOne({ method: 'PUT', url });
    expect(put2.request.body.version).toBe(2);
    expect(put2.request.body.promotionalSmsConsent).toBe(true);
    expect(put2.request.body.transactionalSmsAllowed).toBe(false);
    put2.flush({
      ...basePreferences,
      transactionalSmsAllowed: false,
      promotionalSmsConsent: true,
      version: 3,
    });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.textContent).toContain('Preferências guardadas.');
    http.verify();
    fixture.destroy();
  });

  it.each([false, true])(
    'pede confirmação quando o mesmo campo mudou dos dois lados (escolha local %s)',
    async (localValue) => {
      const { fixture, page } = setup();
      const http = TestBed.inject(HttpTestingController);
      const url = '/api/patients/p1/communication-preferences';
      button(page, 'Consultar preferências')!.click();
      http.expectOne({ method: 'GET', url }).flush(basePreferences);
      await fixture.whenStable();
      fixture.detectChanges();

      const sms = page.querySelector<HTMLInputElement>('input[name="transactionalSms"]')!;
      sms.click();
      if (localValue) sms.click();
      button(page, 'Guardar preferências')!.click();
      http
        .expectOne({ method: 'PUT', url })
        .flush(null, { status: 412, statusText: 'Precondition Failed' });
      http
        .expectOne({ method: 'GET', url })
        .flush({ ...basePreferences, transactionalSmsAllowed: false, version: 2 });
      await fixture.whenStable();
      fixture.detectChanges();

      expect(button(page, 'Guardar preferências')!.disabled).toBe(true);
      http.expectNone({ method: 'PUT', url });
      button(page, localValue ? 'Manter valor atual' : 'Confirmar valor atual')!.click();
      fixture.detectChanges();
      button(page, 'Guardar preferências')!.click();
      const put = http.expectOne({ method: 'PUT', url });
      expect(put.request.body).toMatchObject({ transactionalSmsAllowed: false, version: 2 });
      put.flush({ ...basePreferences, ...put.request.body, version: 3 });
      http.verify();
    },
  );

  it('indica perda de acesso em 403 ao guardar preferências sem oferecer repetir a mesma operação', async () => {
    const { fixture, page } = setup();
    const http = TestBed.inject(HttpTestingController);
    const url = '/api/patients/p1/communication-preferences';

    button(page, 'Consultar preferências')!.click();
    http.expectOne({ method: 'GET', url }).flush(basePreferences);
    await fixture.whenStable();
    fixture.detectChanges();

    button(page, 'Guardar preferências')!.click();
    http.expectOne({ method: 'PUT', url }).flush(null, { status: 403, statusText: 'Forbidden' });
    await fixture.whenStable();
    fixture.detectChanges();

    const form = page.querySelector('form')!;
    expect(form.querySelector('[role="alert"]')?.textContent).toContain('permissão');
    expect(button(form, 'Tentar novamente')).toBeUndefined();
    expect(button(form, 'Guardar preferências')!.disabled).toBe(true);
    http.verify();
    fixture.destroy();
  });

  it('mostra os quatro rótulos ocupados e impede cliques repetidos enquanto os pedidos decorrem', async () => {
    const createObjectURL = vi.fn<(blob: Blob) => string>(() => 'blob:busy');
    const revokeObjectURL = vi.fn();
    vi.stubGlobal('URL', { ...URL, createObjectURL, revokeObjectURL });
    const clickSpy = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});

    try {
      const { fixture, page } = setup();
      const http = TestBed.inject(HttpTestingController);
      const prefsUrl = '/api/patients/p1/communication-preferences';

      // 1) Load preferences busy label + dedupe
      const loadBtn = button(page, 'Consultar preferências')!;
      loadBtn.click();
      loadBtn.click();
      fixture.detectChanges();
      expect(loadBtn.textContent).toContain('A carregar…');
      expect(loadBtn.disabled).toBe(true);
      http.expectOne({ method: 'GET', url: prefsUrl }).flush(basePreferences);
      await fixture.whenStable();
      fixture.detectChanges();

      // 2) Save preferences busy label + dedupe
      const saveBtn = button(page, 'Guardar preferências')!;
      saveBtn.click();
      saveBtn.click();
      fixture.detectChanges();
      expect(saveBtn.textContent).toContain('A guardar…');
      expect(saveBtn.disabled).toBe(true);
      http.expectOne({ method: 'PUT', url: prefsUrl }).flush({ ...basePreferences, version: 2 });
      await fixture.whenStable();
      fixture.detectChanges();

      // 3) Export busy label + dedupe
      button(page, 'Exportar dados')!.click();
      fixture.detectChanges();
      const downloadBtn = button(page, 'Descarregar')!;
      downloadBtn.click();
      downloadBtn.click();
      fixture.detectChanges();
      expect(downloadBtn.textContent).toContain('A exportar…');
      expect(downloadBtn.disabled).toBe(true);
      http
        .expectOne({ method: 'GET', url: '/api/patients/p1/export' })
        .flush(new Blob(['{}'], { type: 'application/json' }));
      await fixture.whenStable();
      fixture.detectChanges();

      // 4) Anonymize busy label + dedupe
      button(page, 'Anonimizar cliente')!.click();
      fixture.detectChanges();
      page.querySelector<HTMLInputElement>('input[autocomplete="off"]')!.value = 'Ana';
      const confirmBtn = button(page, 'Confirmar anonimização')!;
      confirmBtn.click();
      confirmBtn.click();
      fixture.detectChanges();
      expect(confirmBtn.textContent).toContain('A anonimizar…');
      expect(confirmBtn.disabled).toBe(true);
      http.expectOne({ method: 'POST', url: '/api/patients/p1/anonymize' }).flush(null);
      await fixture.whenStable();
      fixture.detectChanges();

      http.verify();
      fixture.destroy();
    } finally {
      clickSpy.mockRestore();
      vi.unstubAllGlobals();
    }
  });
});
