import { TestBed } from '@angular/core/testing';
import { beforeEach, describe, expect, it } from 'vitest';
import { PublicMapCard } from './public-map-card';

describe('PublicMapCard', () => {
  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [PublicMapCard],
    }).compileComponents();
  });

  it('mostra pré-visualização neutra sem iframe antes do clique e carrega Google Maps ao clicar em Ver mapa', () => {
    const fixture = TestBed.createComponent(PublicMapCard);
    fixture.componentRef.setInput('clinicName', 'Atelier Aurora · Porto');
    fixture.componentRef.setInput('address', 'Rua Exemplo, 42, 4050-377 Porto');
    fixture.componentRef.setInput(
      'mapUrl',
      'https://www.google.com/maps/dir/?api=1&destination=Rua%20Exemplo%2C%2042%2C%204050-377%20Porto',
    );
    fixture.componentRef.setInput('locality', 'Porto');
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('iframe')).toBeNull();
    expect(el.textContent).toContain(
      'O mapa é fornecido pelo Google; ao abrir, aplicam-se as regras de privacidade do Google.',
    );
    expect(el.textContent).toContain('Porto');
    expect(el.textContent).toContain('Rua Exemplo, 42, 4050-377 Porto');

    const link = el.querySelector<HTMLAnchorElement>('a[target="_blank"]');
    expect(link).not.toBeNull();
    expect(link?.getAttribute('rel')).toBe('noopener noreferrer');
    expect(link?.textContent?.replace(/\s+/g, ' ').trim()).toBe(
      'Abrir direções (abre no Google Maps)',
    );
    expect(link?.getAttribute('href')).toContain('https://www.google.com/maps/dir/?api=1');

    const openBtn = Array.from(el.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Ver mapa'),
    );
    expect(openBtn).toBeDefined();
    openBtn?.click();
    fixture.detectChanges();

    const iframe = el.querySelector('iframe');
    expect(iframe).not.toBeNull();
    expect(iframe?.getAttribute('src')).toBe(
      'https://www.google.com/maps?q=Rua%20Exemplo%2C%2042%2C%204050-377%20Porto&output=embed',
    );
    expect(iframe?.getAttribute('loading')).toBe('lazy');
    expect(iframe?.getAttribute('referrerpolicy')).toBe('no-referrer-when-downgrade');
    expect(iframe?.getAttribute('title')).toBe('Mapa de localização de Atelier Aurora · Porto');
    expect(
      Array.from(el.querySelectorAll('button')).find((b) => b.textContent?.includes('Ver mapa')),
    ).toBeUndefined();
  });

  it('usa o nome do estabelecimento quando não há localidade e reinicia o mapa ao mudar de morada', () => {
    const fixture = TestBed.createComponent(PublicMapCard);
    fixture.componentRef.setInput('clinicName', 'Espaço Central');
    fixture.componentRef.setInput('address', 'Avenida Principal, 10');
    fixture.componentRef.setInput(
      'mapUrl',
      'https://www.google.com/maps/dir/?api=1&destination=Avenida%20Principal%2C%2010',
    );
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    expect(el.textContent).toContain('Espaço Central');
    expect(el.textContent).toContain('Avenida Principal, 10');

    el.querySelector('button')?.click();
    fixture.detectChanges();
    expect(el.querySelector('iframe')).not.toBeNull();

    fixture.componentRef.setInput('address', 'Rua Nova, 20');
    fixture.detectChanges();
    expect(el.querySelector('iframe')).toBeNull();
  });

  it('omite a ligação de direções quando mapUrl não é uma origem http(s) válida', () => {
    const fixture = TestBed.createComponent(PublicMapCard);
    fixture.componentRef.setInput('clinicName', 'Espaço Central');
    fixture.componentRef.setInput('address', 'Avenida Principal, 10');
    fixture.componentRef.setInput('mapUrl', 'javascript:alert(1)');
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('a[target="_blank"]')).toBeNull();
    expect(el.textContent).toContain('Avenida Principal, 10');
  });
});
