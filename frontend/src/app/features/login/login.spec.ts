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

    button.click();
    button.click();
    fixture.detectChanges();
    expect(login).toHaveBeenCalledTimes(1);
    expect(button.disabled).toBe(true);
    expect(button.getAttribute('aria-busy')).toBe('true');
    expect(button.classList.contains('disabled:opacity-100')).toBe(true);
    expect(button.textContent).toContain('A entrar…');

    reject(new HttpErrorResponse({ status: 0 }));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(button.disabled).toBe(false);
    expect(button.textContent).toContain('Entrar no gabinete');
    expect(host.querySelector('[role="alert"]')?.textContent).toContain('Verifique a ligação');
  });
});
