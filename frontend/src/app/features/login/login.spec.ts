import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { Auth } from '../../core/auth';
import { Branding } from '../../core/branding';
import { Login } from './login';

describe('Entrada da equipa', () => {
  it('mostra o progresso num botão legível, impede cliques repetidos e recupera após falha', async () => {
    let reject!: (error: HttpErrorResponse) => void;
    const login = vi.fn(() => new Promise<void>((_, fail) => (reject = fail)));
    TestBed.configureTestingModule({
      imports: [Login],
      providers: [
        provideRouter([]),
        { provide: Auth, useValue: { login } },
        { provide: Branding, useValue: { custom: () => false } },
      ],
    });
    const fixture = TestBed.createComponent(Login);
    fixture.detectChanges();
    fixture.componentInstance['form'].setValue({ username: 'teste', password: 'fictícia' });
    const host = fixture.nativeElement as HTMLElement;
    const button = host.querySelector<HTMLButtonElement>('button[type="submit"]')!;
    expect(button.querySelector('gf-icon')).not.toBeNull();

    button.click();
    button.click();
    fixture.detectChanges();
    expect(login).toHaveBeenCalledTimes(1);
    expect(button.disabled).toBe(true);
    expect(button.getAttribute('aria-busy')).toBe('true');
    expect(button.classList.contains('disabled:opacity-100')).toBe(true);
    expect(button.textContent).toContain('A entrar…');
    expect(button.querySelector('gf-icon')).toBeNull();

    reject(new HttpErrorResponse({ status: 0 }));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(button.disabled).toBe(false);
    expect(button.textContent).toContain('Entrar no gabinete');
    expect(button.querySelector('gf-icon')).not.toBeNull();
    expect(host.querySelector('[role="alert"]')?.textContent).toContain('Verifique a ligação');
  });

  it('recusa utilizador só com espaços antes de chamar a API', async () => {
    const login = vi.fn();
    TestBed.configureTestingModule({
      imports: [Login],
      providers: [
        provideRouter([]),
        { provide: Auth, useValue: { login } },
        { provide: Branding, useValue: { custom: () => false } },
      ],
    });
    const fixture = TestBed.createComponent(Login);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;
    const user = host.querySelector<HTMLInputElement>('#login-user')!;
    const pass = host.querySelector<HTMLInputElement>('#login-password')!;
    user.value = '   ';
    user.dispatchEvent(new Event('input'));
    pass.value = 'fictícia';
    pass.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    host.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    fixture.detectChanges();

    expect(login).not.toHaveBeenCalled();
    expect(user.getAttribute('aria-invalid')).toBe('true');
    expect(host.querySelector('#user-error')?.textContent).toContain('Indique o seu utilizador.');
  });

  it('permite mostrar e ocultar a palavra-passe na entrada', () => {
    TestBed.configureTestingModule({
      imports: [Login],
      providers: [
        provideRouter([]),
        { provide: Auth, useValue: { login: vi.fn() } },
        { provide: Branding, useValue: { custom: () => false } },
      ],
    });
    const fixture = TestBed.createComponent(Login);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;
    const input = host.querySelector<HTMLInputElement>('#login-password')!;
    const toggle = host.querySelector<HTMLButtonElement>(
      'gf-password-field button[aria-label="Mostrar palavra-passe"]',
    )!;

    expect(toggle).not.toBeNull();
    expect(input.type).toBe('password');
    toggle.click();
    fixture.detectChanges();
    expect(input.type).toBe('text');
  });
});
