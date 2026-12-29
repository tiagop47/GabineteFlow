import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { Auth, Session } from '../core/auth';
import { readScreenLockReturn, saveScreenLockReturn } from '../core/screen-lock-storage';
import { SessionSync } from '../core/session-sync';
import { Reauthentication } from './reauthentication';

describe('Reauthentication', () => {
  let auth: {
    reauthenticate: ReturnType<typeof vi.fn>;
    endServerSession: ReturnType<typeof vi.fn>;
    clearContext: ReturnType<typeof vi.fn>;
  };

  beforeEach(() => {
    auth = {
      reauthenticate: vi.fn().mockResolvedValue(undefined),
      endServerSession: vi.fn().mockResolvedValue(undefined),
      clearContext: vi.fn(),
    };
    TestBed.configureTestingModule({
      imports: [Reauthentication],
      providers: [provideRouter([]), { provide: Auth, useValue: auth }],
    });
    TestBed.inject(Session).user.set({
      id: 'user-1',
      name: 'Sofia Fictícia',
      roles: ['Reception'],
      clinicId: 'clinic-a',
      clinicName: 'Gabinete A',
      timeZone: 'Europe/Lisbon',
    });
  });

  afterEach(() => {
    vi.restoreAllMocks();
    TestBed.resetTestingModule();
  });

  function mount() {
    const fixture = TestBed.createComponent(Reauthentication);
    document.body.appendChild(fixture.nativeElement);
    fixture.detectChanges();
    return fixture;
  }

  it('limpa o bloqueio e avisa os outros separadores mesmo se a saída no servidor falhar', async () => {
    auth.endServerSession.mockRejectedValueOnce(new HttpErrorResponse({ status: 401 }));
    saveScreenLockReturn('operador', '/agenda', 'clinic-a');
    const logout = vi.spyOn(TestBed.inject(SessionSync), 'broadcastLogout');
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(Reauthentication);
    await fixture.componentInstance.signOut();
    expect(auth.endServerSession).toHaveBeenCalledOnce();
    expect(auth.clearContext).toHaveBeenCalledOnce();
    expect(readScreenLockReturn()).toBeNull();
    expect(logout).toHaveBeenCalledOnce();
    expect(navigate).toHaveBeenCalledWith(['/entrar']);
  });

  it('mostra erro PT-PT associado ao campo quando a palavra-passe está vazia', () => {
    const fixture = mount();
    try {
      const html = fixture.nativeElement as HTMLElement;
      const form = html.querySelector('form')!;
      const input = html.querySelector<HTMLInputElement>('input[type="password"]')!;

      expect(form.hasAttribute('novalidate')).toBe(true);
      form.dispatchEvent(new Event('submit', { cancelable: true }));
      fixture.detectChanges();

      expect(auth.reauthenticate).not.toHaveBeenCalled();
      expect(input.getAttribute('aria-invalid')).toBe('true');
      const errorId = input.getAttribute('aria-describedby');
      expect(errorId).toBeTruthy();
      const errorEl = html.querySelector(`#${errorId}`);
      expect(errorEl?.textContent).toContain('Introduza a palavra-passe.');
      expect(document.activeElement).toBe(input);

      input.value = 'a';
      input.dispatchEvent(new Event('input'));
      fixture.detectChanges();
      expect(input.getAttribute('aria-invalid')).toBeNull();
      expect(html.querySelector(`#${errorId}`)).toBeNull();
    } finally {
      fixture.destroy();
      (fixture.nativeElement as HTMLElement).remove();
    }
  });

  it('mantém a palavra-passe e devolve o foco ao campo quando a reautenticação falha', async () => {
    auth.reauthenticate.mockRejectedValueOnce(new HttpErrorResponse({ status: 401 }));
    const fixture = mount();
    try {
      const html = fixture.nativeElement as HTMLElement;
      const form = html.querySelector('form')!;
      const input = html.querySelector<HTMLInputElement>('input[type="password"]')!;

      input.value = 'PalavraPasseTeste123';
      input.dispatchEvent(new Event('input'));
      fixture.detectChanges();

      form.dispatchEvent(new Event('submit', { cancelable: true }));
      await fixture.whenStable();
      fixture.detectChanges();

      expect(auth.reauthenticate).toHaveBeenCalledWith('PalavraPasseTeste123');
      expect(input.value).toBe('PalavraPasseTeste123');
      expect(document.activeElement).toBe(input);
      expect(html.querySelector('gf-alert [role="alert"]')?.textContent).toContain(
        'A sessão terminou ou os dados de acesso não estão corretos.',
      );
    } finally {
      fixture.destroy();
      (fixture.nativeElement as HTMLElement).remove();
    }
  });

  it('limpa o campo apenas depois de a reautenticação ser bem-sucedida', async () => {
    const fixture = mount();
    try {
      const html = fixture.nativeElement as HTMLElement;
      const form = html.querySelector('form')!;
      const input = html.querySelector<HTMLInputElement>('input[type="password"]')!;

      input.value = 'PalavraPasseTeste123';
      input.dispatchEvent(new Event('input'));
      fixture.detectChanges();

      form.dispatchEvent(new Event('submit', { cancelable: true }));
      await fixture.whenStable();
      fixture.detectChanges();

      expect(auth.reauthenticate).toHaveBeenCalledWith('PalavraPasseTeste123');
      expect(input.value).toBe('');
    } finally {
      fixture.destroy();
      (fixture.nativeElement as HTMLElement).remove();
    }
  });
});
