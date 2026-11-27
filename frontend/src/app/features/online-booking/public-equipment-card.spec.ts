import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { vi } from 'vitest';
import {
  PublicEquipmentAvailability,
  PublicHomeEquipment,
  PublicHomeService,
} from './online-booking-api';
import { PublicEquipmentCard } from './public-equipment-card';

describe('PublicEquipmentCard', () => {
  let fixture: ComponentFixture<PublicEquipmentCard>;

  const baseEquipment: PublicHomeEquipment = {
    id: 'eq-1',
    name: 'Cabine 01',
    description: 'Ambiente silencioso com controlo individual.',
    imageUrl: '/api/public/booking/espaco-exemplo/equipment/eq-1',
    inMaintenance: false,
  };

  const baseService: PublicHomeService = {
    id: 'srv-1',
    name: 'Sessão 30 min',
    durationMinutes: 30,
    description: null,
    category: null,
    equipmentId: 'eq-1',
  };

  const baseAvailability: PublicEquipmentAvailability = {
    equipmentId: 'eq-1',
    name: 'Cabine 01',
    imageUrl: null,
    inMaintenance: false,
    nextFreeStartsAtUtc: '2026-11-07T15:25:00Z',
    serviceId: 'srv-1',
  };

  const root = () => fixture.nativeElement as HTMLElement;

  beforeEach(() => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-11-07T10:00:00Z'));
    TestBed.configureTestingModule({
      imports: [PublicEquipmentCard],
      providers: [provideRouter([])],
    });
    fixture = TestBed.createComponent(PublicEquipmentCard);
    fixture.componentRef.setInput('equipment', baseEquipment);
    fixture.componentRef.setInput('slug', 'espaco-exemplo');
    fixture.componentRef.setInput('timeZone', 'Europe/Lisbon');
    fixture.componentRef.setInput('bookingAvailable', true);
    fixture.componentRef.setInput('services', [baseService]);
    fixture.componentRef.setInput('availability', baseAvailability);
    fixture.componentRef.setInput('phone', '+351 210 000 000');
    fixture.componentRef.setInput('toneIndex', 2);
  });

  afterEach(() => {
    fixture.destroy();
    vi.useRealTimers();
  });

  it('mostra a foto, a etiqueta de estado e ação Ver disponibilidade sem frase repetida', () => {
    fixture.detectChanges();

    const img = root().querySelector('img');
    expect(img?.getAttribute('src')).toBe(baseEquipment.imageUrl);
    expect(img?.getAttribute('alt')).toBe('');

    const badge = root().querySelector('[data-testid="equipment-status-badge"]');
    expect(badge?.textContent?.trim()).toBe('Livre às 15:25');

    const estimate = root().querySelector('[data-testid="equipment-estimate"]');
    expect(estimate?.textContent?.replace(/\s+/g, ' ').trim()).toBe('Ver disponibilidade');
    const cta = estimate?.querySelector<HTMLAnchorElement>('a[aria-label]');
    expect(cta?.getAttribute('href')).toBe('/marcar/espaco-exemplo?servico=srv-1');
    expect(cta?.getAttribute('aria-label')).toBe('Ver disponibilidade de Cabine 01');
    expect(cta?.classList.contains('after:inset-0')).toBe(true);
  });

  it('mostra sempre a hora para hoje (incluindo nos próximos 15 min), amanhã e dia da semana', () => {
    fixture.componentRef.setInput('availability', {
      ...baseAvailability,
      nextFreeStartsAtUtc: '2026-11-07T10:10:00Z',
    });
    fixture.detectChanges();
    expect(
      root().querySelector('[data-testid="equipment-status-badge"]')?.textContent?.trim(),
    ).toBe('Livre às 10:10');

    fixture.componentRef.setInput('availability', {
      ...baseAvailability,
      nextFreeStartsAtUtc: '2026-11-08T09:00:00Z',
    });
    fixture.detectChanges();
    expect(
      root().querySelector('[data-testid="equipment-status-badge"]')?.textContent?.trim(),
    ).toBe('Livre amanhã às 09:00');

    // 2026-11-13 is Friday
    fixture.componentRef.setInput('availability', {
      ...baseAvailability,
      nextFreeStartsAtUtc: '2026-11-13T10:30:00Z',
    });
    fixture.detectChanges();
    expect(
      root().querySelector('[data-testid="equipment-status-badge"]')?.textContent?.trim(),
    ).toBe('Livre sexta às 10:30');
  });

  it('usa a ilustração quando a fotografia não pertence à API pública', () => {
    fixture.componentRef.setInput('equipment', { ...baseEquipment, imageUrl: '/equipment/eq-1' });
    fixture.detectChanges();
    expect(root().querySelector('img')).toBeNull();
    expect(root().querySelector('[data-testid="equipment-placeholder"]')).not.toBeNull();
  });

  it('recua para ilustração neutra tonal quando a foto falha ou não existe', () => {
    fixture.detectChanges();
    const img = root().querySelector('img')!;
    img.dispatchEvent(new Event('error'));
    fixture.detectChanges();

    expect(root().querySelector('img')).toBeNull();
    const placeholder = root().querySelector('[data-testid="equipment-placeholder"]');
    expect(placeholder).not.toBeNull();
    expect(placeholder?.classList.contains('public-tone-2')).toBe(true);
    expect(placeholder?.querySelector('svg')).not.toBeNull();
  });

  it('mostra Indisponível e desativa ligações quando em manutenção', () => {
    fixture.componentRef.setInput('equipment', { ...baseEquipment, inMaintenance: true });
    fixture.componentRef.setInput('availability', {
      ...baseAvailability,
      inMaintenance: true,
      nextFreeStartsAtUtc: null,
      serviceId: null,
    });
    fixture.detectChanges();

    const badge = root().querySelector('[data-testid="equipment-status-badge"]');
    expect(badge?.textContent?.trim()).toBe('Indisponível');
    expect(root().querySelector('a[href^="/marcar/"]')).toBeNull();
    expect(root().querySelector('[data-testid="equipment-estimate"]')).toBeNull();
    expect(root().querySelector('article')?.classList.contains('hover:shadow-card-hover')).toBe(
      false,
    );
  });

  it('mostra Sem vagas esta semana quando tem serviço online mas sem vagas nos próximos 7 dias', () => {
    fixture.componentRef.setInput('availability', {
      ...baseAvailability,
      nextFreeStartsAtUtc: null,
      serviceId: null,
    });
    fixture.detectChanges();

    expect(
      root().querySelector('[data-testid="equipment-status-badge"]')?.textContent?.trim(),
    ).toBe('Sem vagas esta semana');
    const cta = root().querySelector<HTMLAnchorElement>(
      '[data-testid="equipment-estimate"] a[aria-label]',
    );
    expect(cta?.textContent?.trim()).toBe('Ver disponibilidade');
    expect(cta?.getAttribute('href')).toBe('/marcar/espaco-exemplo?servico=srv-1');
  });

  it('mostra Marcação na loja com telefone quando a máquina não tem serviço online', () => {
    fixture.componentRef.setInput('services', []);
    fixture.componentRef.setInput('availability', {
      ...baseAvailability,
      nextFreeStartsAtUtc: null,
      serviceId: null,
    });
    fixture.detectChanges();

    expect(
      root().querySelector('[data-testid="equipment-status-badge"]')?.textContent?.trim(),
    ).toBe('Marcação na loja');
    const telLink = root().querySelector<HTMLAnchorElement>(
      '[data-testid="equipment-estimate"] a[href^="tel:"]',
    );
    expect(telLink?.getAttribute('href')).toBe('tel:+351210000000');
    expect(telLink?.textContent?.trim()).toBe('+351 210 000 000');
  });
});
