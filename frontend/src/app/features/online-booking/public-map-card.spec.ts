import { TestBed } from '@angular/core/testing';
import { beforeEach, describe, expect, it } from 'vitest';
import { PublicMapCard } from './public-map-card';

describe('PublicMapCard', () => {
  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [PublicMapCard],
    }).compileComponents();
  });

  it('renderiza mapa SVG estático sem iframe e link seguro para direções no Google Maps', () => {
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
    const svg = el.querySelector('svg[role="img"]');
    expect(svg).not.toBeNull();
    expect(svg?.getAttribute('aria-label')).toBe(
      'Mapa ilustrativo da localização de Atelier Aurora · Porto',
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
  });

  it('usa o nome do estabelecimento no rodapé do mapa quando não há localidade', () => {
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
  });
});
