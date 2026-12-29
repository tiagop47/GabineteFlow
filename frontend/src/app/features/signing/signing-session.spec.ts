import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { Auth, Session } from '../../core/auth';
import { SessionSync } from '../../core/session-sync';
import { SigningHandoff } from './signing-handoff';
import { SigningSession } from './signing-session';

describe('SigningSession', () => {
  let http: HttpTestingController;
  let handoff: SigningHandoff;
  let auth: Auth;
  let router: Router;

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
      imports: [SigningSession],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    handoff = TestBed.inject(SigningHandoff);
    auth = TestBed.inject(Auth);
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

  async function bootstrapPendingSession() {
    handoff.stage({
      requestId: 'req-1',
      accessSecret: 'one-time-secret',
      returnUrl: '/pacientes/p-1',
    });
    const fixture = TestBed.createComponent(SigningSession);
    fixture.detectChanges();

    // Secret is consumed immediately from memory.
    expect(handoff.consume()).toBeNull();

    http.expectOne('/api/auth/csrf').flush({ token: 'anon-csrf' });
    const open = http.expectOne('/api/signing/session/open');
    expect(open.request.body).toEqual({ requestId: 'req-1', secret: 'one-time-secret' });
    open.flush(null);
    await Promise.resolve();

    http.expectOne('/api/signing/session').flush({
      status: 'Pending',
      csrfToken: 'session-csrf',
      kind: 'RgpdMarketingConsent',
      title: 'Consentimento RGPD',
      clinicName: 'Clínica Sol',
      renderedText: 'Texto inicial do documento.',
      renderedSha256: 'hash-initial',
      rendererVersion: 1,
      expiresAtUtc: '2026-11-25T16:00:00Z',
      signedDocumentId: null,
      signedAtUtc: null,
      options: [
        { key: 'promotionalSms', label: 'SMS promocional' },
        { key: 'promotionalEmail', label: 'Email promocional' },
      ],
    });
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  it('isola os outros separadores ao abrir, mesmo que a leitura do documento falhe', async () => {
    const mode = vi.spyOn(TestBed.inject(SessionSync), 'broadcastSigningMode');
    handoff.stage({ requestId: 'req-1', accessSecret: 'test', returnUrl: '/agenda' });
    const fixture = TestBed.createComponent(SigningSession);
    fixture.detectChanges();
    http.expectOne('/api/auth/csrf').flush({ token: 't' });
    const open = http.expectOne('/api/signing/session/open');
    expect(mode).not.toHaveBeenCalled();
    open.flush(null);
    await Promise.resolve();
    expect(TestBed.inject(Session).signingModeActive()).toBe(true);
    expect(mode).toHaveBeenCalledWith(true);
    http.expectOne('/api/signing/session').flush({}, { status: 503, statusText: 'Unavailable' });
    await fixture.whenStable();
    expect(mode).toHaveBeenCalledOnce();
    expect(TestBed.inject(Session).signingModeActive()).toBe(true);
  });

  it('mantém as opções por escolher, anuncia o que falta só ao confirmar e envia quando completo', async () => {
    const fixture = await bootstrapPendingSession();
    const el = fixture.nativeElement as HTMLElement;

    const radios = Array.from(
      el.querySelectorAll('input[type="radio"]') as NodeListOf<HTMLInputElement>,
    );
    expect(radios.length).toBe(4);
    expect(radios.every((r) => !r.checked)).toBe(true);

    const confirmBtn = Array.from(
      el.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((b) => b.textContent?.includes('Confirmar assinatura'))!;
    expect(confirmBtn.disabled).toBe(false);
    const hint = el.querySelector('#missing-requirements')!;
    const hintText = hint.textContent;
    expect(confirmBtn.getAttribute('aria-describedby')).toBe(hint.id);
    expect(hint.closest('[role="status"], [role="alert"], [aria-live]')).toBeNull();
    expect(el.textContent).not.toContain('Para confirmar, falta');

    // Select SMS = Sim -> triggers preview.
    radios[0].click();
    fixture.detectChanges();
    const preview1 = http.expectOne('/api/signing/session/preview');
    expect(preview1.request.headers.get('X-CSRF-TOKEN')).toBe('session-csrf');
    preview1.flush({
      renderedText: 'Texto atualizado 1',
      renderedSha256: 'hash-1',
      rendererVersion: 1,
    });
    await fixture.whenStable();
    fixture.detectChanges();

    // Select Email = Não -> triggers preview.
    radios[3].click();
    fixture.detectChanges();
    const preview2 = http.expectOne('/api/signing/session/preview');
    preview2.flush({
      renderedText: 'Texto atualizado 2',
      renderedSha256: 'hash-2',
      rendererVersion: 1,
    });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(hint.textContent).toBe(hintText);
    expect(el.textContent).not.toContain('Para confirmar, falta');
    confirmBtn.click();
    fixture.detectChanges();
    expect(el.querySelector('gf-alert[tone="danger"]')?.textContent).toContain(
      'indicar o nome completo de quem assina',
    );
    http.expectNone('/api/signing/session/sign');

    // Fill signer name and provide a stroke.
    const nameInput = el.querySelector('input[type="text"]') as HTMLInputElement;
    nameInput.value = 'João Martins';
    nameInput.dispatchEvent(new Event('input'));
    (fixture.componentInstance as unknown as { updateStrokes: (s: unknown) => void }).updateStrokes(
      [
        [
          [100, 100],
          [500, 500],
        ],
      ],
    );
    fixture.detectChanges();

    expect(confirmBtn.disabled).toBe(false);
    expect(el.textContent).not.toContain('Para confirmar, falta');

    // Network error preserves strokes, choices, and signer name!
    confirmBtn.click();
    fixture.detectChanges();
    const failedSign = http.expectOne('/api/signing/session/sign');
    failedSign.error(new ProgressEvent('error'), { status: 0, statusText: 'Unknown Error' });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(el.textContent).toContain('A sua assinatura e opções foram mantidas');
    expect(radios[0].checked).toBe(true);
    expect(radios[3].checked).toBe(true);
    expect(nameInput.value).toBe('João Martins');
    expect(confirmBtn.disabled).toBe(false);

    // Retry succeeds -> shows confirmation and loads copy.
    confirmBtn.click();
    fixture.detectChanges();
    const okSign = http.expectOne('/api/signing/session/sign');
    expect(okSign.request.body).toEqual({
      options: { promotionalSms: true, promotionalEmail: false },
      signerName: 'João Martins',
      strokes: [
        [
          [100, 100],
          [500, 500],
        ],
      ],
      expectedRenderedSha256: 'hash-2',
      rendererVersion: 1,
    });
    okSign.flush({
      signedDocumentId: 'doc-99',
      documentSha256: 'hash-2',
      signedAtUtc: '2026-11-25T15:00:00Z',
    });
    await fixture.whenStable();
    fixture.detectChanges();

    const copyReq = http.expectOne('/api/signing/session/copy');
    copyReq.flush({
      formatVersion: 1,
      signedDocumentId: 'doc-99',
      signingRequestId: 'req-1',
      kind: 'RgpdMarketingConsent',
      templateKey: 'rgpd-marketing',
      templateRevision: 1,
      rendererVersion: 1,
      title: 'Consentimento RGPD',
      documentText: 'Texto atualizado 2',
      documentSha256: 'hash-2',
      options: { promotionalSms: true, promotionalEmail: false },
      signerName: 'João Martins',
      strokeFormatVersion: 1,
      signedAtUtc: '2026-11-25T15:00:00Z',
      strokes: [
        [
          [100, 100],
          [500, 500],
        ],
      ],
      witnessStaffMemberId: 'staff-1',
      clinicId: 'clinic-1',
      clinicName: 'Clínica Sol',
    });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(el.textContent).toContain('Documento assinado. Entregue o tablet na receção.');
    expect(el.textContent).toContain('Imprimir / Guardar PDF');
  });

  function requireStaffReauthentication(): Session {
    const session = TestBed.inject(Session);
    session.user.set({
      id: 'user',
      name: 'Operador',
      roles: ['Reception'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });
    session.reauthenticationRequired.set(true);
    return session;
  }

  it.each(['Pending', 'Signed'])('isola o tablet ao recarregar um pedido %s', async (status) => {
    const session = requireStaffReauthentication();
    const mode = vi.spyOn(TestBed.inject(SessionSync), 'broadcastSigningMode');
    const fixture = TestBed.createComponent(SigningSession);
    fixture.detectChanges();
    http.expectOne('/api/signing/session').flush({ status, csrfToken: 'session-csrf' });
    await Promise.resolve();
    if (status === 'Signed') {
      http
        .expectOne('/api/signing/session/copy')
        .flush({}, { status: 503, statusText: 'Unavailable' });
    }
    await fixture.whenStable();
    expect(session.user()).toBeNull();
    expect(session.reauthenticationRequired()).toBe(false);
    expect(session.signingModeActive()).toBe(true);
    expect(mode).toHaveBeenCalledOnce();
    expect(mode).toHaveBeenCalledWith(true);
  });

  it.each([
    { status: 410, statusText: 'Gone', code: 'SigningSessionExpired', message: 'expirou' },
    { status: 409, statusText: 'Conflict', code: 'SigningRequestCancelled', message: 'cancelado' },
  ])(
    'mantém o tablet isolado quando o pedido $message ($status)',
    async ({ status, statusText, code, message }) => {
      const session = requireStaffReauthentication();
      const mode = vi.spyOn(TestBed.inject(SessionSync), 'broadcastSigningMode');
      const fixture = TestBed.createComponent(SigningSession);
      fixture.detectChanges();
      http.expectOne('/api/signing/session').flush({ code }, { status, statusText });
      await Promise.resolve();
      http.expectOne('/api/signing/session/exit-options').flush({ hasDistinctIssuer: false });
      await fixture.whenStable();
      fixture.detectChanges();
      expect(fixture.nativeElement.textContent).toContain(message);
      expect(session.user()).toBeNull();
      expect(session.reauthenticationRequired()).toBe(false);
      expect(session.signingModeActive()).toBe(true);
      expect(mode).toHaveBeenCalledOnce();
      expect(mode).toHaveBeenCalledWith(true);
    },
  );

  it('não bloqueia a saída de um tablet desativado noutro separador por haver rascunho', async () => {
    const fixture = await bootstrapPendingSession();
    const input = fixture.nativeElement.querySelector('input[type="text"]') as HTMLInputElement;
    input.value = 'Assinante';
    input.dispatchEvent(new Event('input'));
    expect(fixture.componentInstance.hasUnsavedChanges()).toBe(true);
    TestBed.inject(Session).signingModeActive.set(false);
    expect(fixture.componentInstance.hasUnsavedChanges()).toBe(false);
  });

  it('unlocks with PIN and returns to login when staff session is no longer valid', async () => {
    const session = TestBed.inject(Session);
    session.signingModeActive.set(true);
    const mode = vi.spyOn(TestBed.inject(SessionSync), 'broadcastSigningMode');
    const restoreSpy = vi.spyOn(auth, 'restore').mockResolvedValue(false);
    const navSpy = vi.spyOn(router, 'navigate').mockResolvedValue(true);

    const fixture = TestBed.createComponent(SigningSession);
    fixture.detectChanges();
    http
      .expectOne('/api/signing/session')
      .flush({ code: 'SigningSessionExpired' }, { status: 410, statusText: 'Gone' });
    await Promise.resolve();
    http.expectOne('/api/signing/session/exit-options').flush({ hasDistinctIssuer: false });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(mode).not.toHaveBeenCalled();
    (fixture.componentInstance as unknown as { openUnlockDialog: () => void }).openUnlockDialog();
    fixture.detectChanges();

    const pinInput = fixture.nativeElement.querySelector(
      'input[type="password"]',
    ) as HTMLInputElement;
    pinInput.value = '123456';
    pinInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    const form = fixture.nativeElement.querySelector('form') as HTMLFormElement;
    form.dispatchEvent(new Event('submit'));
    fixture.detectChanges();

    http.expectOne('/api/signing/session/csrf').flush({ token: 'session-unlock-csrf' });
    const unlockReq = http.expectOne('/api/signing/session/unlock');
    expect(unlockReq.request.headers.get('X-CSRF-TOKEN')).toBe('session-unlock-csrf');
    expect(unlockReq.request.body).toEqual({ actor: null, pin: '123456' });
    unlockReq.flush(null);

    await fixture.whenStable();
    await Promise.resolve();
    await Promise.resolve();
    expect(restoreSpy).toHaveBeenCalled();
    expect(session.signingModeActive()).toBe(false);
    expect(mode).toHaveBeenCalledWith(false);
    expect(mode).toHaveBeenCalledBefore(restoreSpy);
    expect(navSpy).toHaveBeenCalledWith(['/entrar'], { replaceUrl: true });
    fixture.destroy();
  });

  it('never offers the logged collaborator: only the request witness or issuer can unlock', async () => {
    const session = TestBed.inject(Session);
    session.user.set({
      id: 'user-1',
      name: 'Ana Receção',
      roles: ['Reception'],
      clinicId: 'clinic-1',
      clinicName: 'Clínica Sol',
      timeZone: 'Europe/Lisbon',
      staffMemberId: 'staff-9',
    });
    const restoreSpy = vi.spyOn(auth, 'restore').mockResolvedValue(false);
    const navSpy = vi.spyOn(router, 'navigate').mockResolvedValue(true);

    const fixture = TestBed.createComponent(SigningSession);
    fixture.detectChanges();
    http
      .expectOne('/api/signing/session')
      .flush({ code: 'SigningSessionExpired' }, { status: 410, statusText: 'Gone' });
    await Promise.resolve();
    http.expectOne('/api/signing/session/exit-options').flush({ hasDistinctIssuer: false });
    await fixture.whenStable();
    fixture.detectChanges();

    (fixture.componentInstance as unknown as { openUnlockDialog: () => void }).openUnlockDialog();
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    // Without a distinct issuer the dialog asks straight for the witness PIN: no staff picker at all.
    expect(el.textContent).not.toContain('Quem sai?');
    expect(el.textContent).not.toContain('Eu —');
    expect(el.textContent).toContain('PIN da testemunha do pedido');
    expect(el.querySelectorAll('input[name="unlock-actor"]').length).toBe(0);

    const pinInput = el.querySelector('input[type="password"]') as HTMLInputElement;
    pinInput.value = '1234';
    pinInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    (el.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    fixture.detectChanges();
    http.expectOne('/api/signing/session/csrf').flush({ token: 'unlock-csrf' });
    const unlockReq = http.expectOne('/api/signing/session/unlock');
    expect(unlockReq.request.body).toEqual({ actor: null, pin: '1234' });
    unlockReq.flush(null);

    await fixture.whenStable();
    await Promise.resolve();
    await Promise.resolve();
    expect(restoreSpy).toHaveBeenCalled();
    expect(navSpy).toHaveBeenCalledWith(['/entrar'], { replaceUrl: true });
    fixture.destroy();
    restoreSpy.mockRestore();
    navSpy.mockRestore();
  });

  it('sends the witness unlock and explains PIN failures', async () => {
    const session = TestBed.inject(Session);
    session.user.set({
      id: 'user-1',
      name: 'Ana Receção',
      roles: ['Reception'],
      clinicId: 'clinic-1',
      clinicName: 'Clínica Sol',
      timeZone: 'Europe/Lisbon',
      staffMemberId: 'staff-9',
    });
    vi.spyOn(auth, 'restore').mockResolvedValue(false);
    vi.spyOn(router, 'navigate').mockResolvedValue(true);

    const fixture = TestBed.createComponent(SigningSession);
    fixture.detectChanges();
    http
      .expectOne('/api/signing/session')
      .flush({ code: 'SigningSessionExpired' }, { status: 410, statusText: 'Gone' });
    await Promise.resolve();
    http.expectOne('/api/signing/session/exit-options').flush({ hasDistinctIssuer: false });
    await fixture.whenStable();
    fixture.detectChanges();

    (fixture.componentInstance as unknown as { openUnlockDialog: () => void }).openUnlockDialog();
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    const pinInput = el.querySelector('input[type="password"]') as HTMLInputElement;
    pinInput.value = '9999';
    pinInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    (el.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    fixture.detectChanges();
    http.expectOne('/api/signing/session/csrf').flush({ token: 'unlock-csrf' });
    const unlockReq = http.expectOne('/api/signing/session/unlock');
    expect(unlockReq.request.body).toEqual({ actor: null, pin: '9999' });
    unlockReq.flush({ code: 'PinRefused' }, { status: 403, statusText: 'Forbidden' });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(el.textContent).toContain('PIN inválido ou colaborador sem PIN definido.');
    fixture.destroy();
  });

  it('keeps PIN exit available when session was closed on another device (401 on GET /session, 200 on /session/csrf)', async () => {
    const mode = vi.spyOn(TestBed.inject(SessionSync), 'broadcastSigningMode');
    const fixture = TestBed.createComponent(SigningSession);
    fixture.detectChanges();
    http
      .expectOne('/api/signing/session')
      .flush({ code: 'SigningSessionInvalid' }, { status: 401, statusText: 'Unauthorized' });
    await Promise.resolve();
    expect(mode).not.toHaveBeenCalled();
    http.expectOne('/api/signing/session/csrf').flush({ token: 'still-locked-csrf' });
    await Promise.resolve();
    http.expectOne('/api/signing/session/exit-options').flush({ hasDistinctIssuer: false });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('cancelado');
    expect(fixture.nativeElement.textContent).toContain('Sair com PIN de funcionário');
    expect(mode).toHaveBeenCalledWith(true);
    expect(TestBed.inject(Session).signingModeActive()).toBe(true);
    fixture.destroy();
  });

  it('offers the issuer exit after a reload on an expired request when exit-options says so', async () => {
    const restoreSpy = vi.spyOn(auth, 'restore').mockResolvedValue(false);
    const navSpy = vi.spyOn(router, 'navigate').mockResolvedValue(true);

    const fixture = TestBed.createComponent(SigningSession);
    fixture.detectChanges();
    http
      .expectOne('/api/signing/session')
      .flush({ code: 'SigningSessionExpired' }, { status: 410, statusText: 'Gone' });
    await Promise.resolve();
    http.expectOne('/api/signing/session/exit-options').flush({ hasDistinctIssuer: true });
    await Promise.resolve();
    await Promise.resolve();
    await fixture.whenStable();
    fixture.detectChanges();

    (fixture.componentInstance as unknown as { openUnlockDialog: () => void }).openUnlockDialog();
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    expect(el.textContent).toContain('Emissor do pedido');
    expect(el.textContent).toContain('Testemunha do pedido');

    const issuerRadio = el.querySelector<HTMLInputElement>('input[name="unlock-actor"]')!;
    issuerRadio.click();
    fixture.detectChanges();

    const pinInput = el.querySelector('input[type="password"]') as HTMLInputElement;
    pinInput.value = '135790';
    pinInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    (el.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    fixture.detectChanges();
    http.expectOne('/api/signing/session/csrf').flush({ token: 'issuer-csrf' });
    const unlockReq = http.expectOne('/api/signing/session/unlock');
    expect(unlockReq.request.body).toEqual({ actor: 'issuer', pin: '135790' });
    unlockReq.flush(null);

    await fixture.whenStable();
    await Promise.resolve();
    await Promise.resolve();
    expect(navSpy).toHaveBeenCalledWith(['/entrar'], { replaceUrl: true });
    fixture.destroy();
    restoreSpy.mockRestore();
    navSpy.mockRestore();
  });

  it('offers issuer vs witness after reload when hasDistinctIssuer is true and supports abandon to /entrar', async () => {
    const session = TestBed.inject(Session);
    const sync = TestBed.inject(SessionSync);
    const mode = vi.spyOn(sync, 'broadcastSigningMode');
    const logout = vi.spyOn(sync, 'broadcastLogout');
    session.selectEstablishment('clinic');
    const navSpy = vi.spyOn(router, 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(SigningSession);
    fixture.detectChanges();

    http.expectOne('/api/signing/session').flush({
      status: 'Pending',
      csrfToken: 'csrf-pending',
      kind: 'RgpdMarketingConsent',
      title: 'Consentimento RGPD',
      clinicName: 'Clínica Sol',
      options: [
        { key: 'promotionalSms', label: 'SMS' },
        { key: 'promotionalEmail', label: 'Email' },
      ],
      renderedText: 'Texto',
      renderedSha256: 'abc',
      rendererVersion: 1,
      expiresAtUtc: '2026-11-27T19:00:00Z',
      signedDocumentId: null,
      signedAtUtc: null,
      hasDistinctIssuer: true,
    });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(session.signingModeActive()).toBe(true);
    expect(mode).toHaveBeenCalledWith(true);

    (fixture.componentInstance as unknown as { openUnlockDialog: () => void }).openUnlockDialog();
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    expect(el.textContent).toContain('Emissor do pedido');
    expect(el.textContent).toContain('Testemunha do pedido');

    const abandonTrigger = Array.from(el.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Terminar sessão da equipa e sair'),
    )!;
    abandonTrigger.click();
    fixture.detectChanges();

    const confirmBtn = Array.from(el.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Confirmar fim de sessão'),
    )!;
    confirmBtn.click();
    fixture.detectChanges();

    const abandonReq = http.expectOne('/api/signing/session/abandon');
    expect(abandonReq.request.headers.get('X-CSRF-TOKEN')).toBe('csrf-pending');
    expect(logout).not.toHaveBeenCalled();
    abandonReq.flush(null);

    await fixture.whenStable();
    await Promise.resolve();
    expect(session.signingModeActive()).toBe(false);
    expect(mode.mock.calls).toEqual([[true], [false]]);
    expect(session.establishmentId()).toBeNull();
    expect(logout).toHaveBeenCalledOnce();
    expect(navSpy).toHaveBeenCalledWith(['/entrar'], { replaceUrl: true });
    fixture.destroy();
  });

  it('CX-121: oferece «Anular» após «Limpar» apenas em memória e elimina os traços quando a sessão termina', async () => {
    const setItemLocal = vi.spyOn(Storage.prototype, 'setItem');
    const fixture = await bootstrapPendingSession();
    setItemLocal.mockClear();
    const el = fixture.nativeElement as HTMLElement;
    const component = fixture.componentInstance as unknown as {
      updateStrokes: (s: readonly (readonly [number, number])[]) => void;
      strokes: () => readonly (readonly [number, number])[];
    };
    const drawn = [
      [
        [100, 200],
        [450, 350],
      ],
    ] as const;

    component.updateStrokes(drawn as unknown as readonly (readonly [number, number])[]);
    fixture.detectChanges();

    const button = (label: string) =>
      Array.from(el.querySelectorAll('button')).find((b) => b.textContent?.trim() === label);

    expect(button('Anular')).toBeUndefined();

    // Clearing stores previous strokes in memory only and shows Anular.
    button('Limpar')!.click();
    fixture.detectChanges();
    expect(component.strokes()).toEqual([]);
    expect(setItemLocal).not.toHaveBeenCalled();
    expect(button('Anular')).toBeDefined();

    // Clicking Anular restores the previous strokes and clears the undo banner.
    button('Anular')!.click();
    fixture.detectChanges();
    expect(component.strokes()).toEqual(drawn);
    expect(button('Anular')).toBeUndefined();

    // Starting a new stroke after Limpar invalidates the previous undo buffer.
    button('Limpar')!.click();
    fixture.detectChanges();
    expect(button('Anular')).toBeDefined();
    component.updateStrokes([
      [
        [10, 10],
        [20, 20],
      ],
    ] as unknown as readonly (readonly [number, number])[]);
    fixture.detectChanges();
    expect(button('Anular')).toBeUndefined();

    // Ending the session (e.g. 410 expired) wipes the undo buffer and strokes from memory.
    button('Limpar')!.click();
    fixture.detectChanges();
    expect(button('Anular')).toBeDefined();

    const radios = el.querySelectorAll<HTMLInputElement>('input[type="radio"]');
    radios[0].click();
    fixture.detectChanges();
    http
      .expectOne('/api/signing/session/preview')
      .flush({ code: 'SigningSessionExpired' }, { status: 410, statusText: 'Gone' });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(el.textContent).toContain('expirou');
    expect(button('Anular')).toBeUndefined();
    expect(component.strokes()).toEqual([]);
    setItemLocal.mockRestore();
    fixture.destroy();
  });
});
