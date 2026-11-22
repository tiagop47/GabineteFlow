import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { Auth, Session } from '../core/auth';
import { Branding } from '../core/branding';
import { ClinicApi } from '../core/clinic-api';
import { Shell } from './shell';

describe('Gaveta da navegação', () => {
  it('isola o fundo abaixo de lg, restaura o foco e liberta o scroll ao fechar ou destruir', async () => {
    const original = window.matchMedia;
    const screen = Object.assign(new EventTarget(), {
      matches: true,
      media: '(max-width: 1023px)',
    });
    window.matchMedia = vi.fn(() => screen as unknown as MediaQueryList);
    try {
      TestBed.configureTestingModule({
        imports: [Shell],
        providers: [
          provideRouter([]),
          provideHttpClient(),
          provideHttpClientTesting(),
          { provide: Auth, useValue: {} },
          { provide: Branding, useValue: { custom: () => false, name: () => 'GabineteFlow' } },
          { provide: ClinicApi, useValue: { communicationsHealth: () => of({ warnings: [] }) } },
        ],
      });
      TestBed.inject(Session).user.set({
        id: 'user',
        name: 'Ana',
        roles: ['Admin'],
        clinicId: 'clinic',
        clinicName: 'Gabinete',
        timeZone: 'Europe/Lisbon',
      });
      const fixture = TestBed.createComponent(Shell);
      fixture.detectChanges();
      const html = fixture.nativeElement as HTMLElement;
      const menu = html.querySelector<HTMLButtonElement>('.topbar .menu-button')!;
      const workspace = html.querySelector('.workspace')!;
      for (const path of ['/agenda', '/pacientes', '/vendas', '/caixa', '/equipamentos'])
        expect(html.querySelector('nav > a[href="' + path + '"]')).not.toBeNull();

      menu.click();
      fixture.detectChanges();
      expect(workspace.hasAttribute('inert')).toBe(true);
      expect(html.querySelector('.skip-link')?.hasAttribute('inert')).toBe(true);
      expect(html.querySelector('aside')?.hasAttribute('inert')).toBe(false);
      expect(document.body.classList.contains('overflow-hidden')).toBe(true);
      await new Promise((resolve) => setTimeout(resolve));
      expect(document.activeElement?.closest('nav')).toBe(html.querySelector('nav'));

      screen.dispatchEvent(Object.assign(new Event('change'), { matches: false }));
      fixture.detectChanges();
      expect(workspace.hasAttribute('inert')).toBe(false);
      expect(document.body.classList.contains('overflow-hidden')).toBe(false);
      screen.dispatchEvent(Object.assign(new Event('change'), { matches: true }));
      fixture.detectChanges();

      document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
      fixture.detectChanges();
      await new Promise((resolve) => setTimeout(resolve));
      expect(workspace.hasAttribute('inert')).toBe(false);
      expect(document.body.classList.contains('overflow-hidden')).toBe(false);
      expect(document.activeElement).toBe(menu);

      menu.click();
      fixture.detectChanges();
      expect(document.body.classList.contains('overflow-hidden')).toBe(true);
      fixture.destroy();
      expect(document.body.classList.contains('overflow-hidden')).toBe(false);
    } finally {
      window.matchMedia = original;
    }
  });
});
