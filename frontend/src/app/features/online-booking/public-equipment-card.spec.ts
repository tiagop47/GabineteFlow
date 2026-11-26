import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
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
    fixture.componentRef.setInput('toneIndex', 2);
  });

  afterEach(() => fixture.destroy());

  it('mostra a foto, a etiqueta de estado sobre a foto e a ação Marcar', () => {
    fixture.detectChanges();

    const img = root().querySelector('img');
    expect(img?.getAttribute('src')).toBe(baseEquipment.imageUrl);
    expect(img?.getAttribute('alt')).toBe('');

    const badge = root().querySelector('[data-testid="equipment-status-badge"]');
    expect(badge?.textContent?.trim()).toBe('Livre às 15:25');

    const estimate = root().querySelector('[data-testid="equipment-estimate"]');
    expect(estimate?.textContent?.replace(/\s+/g, ' ').trim()).toBe(
      'Próxima vaga estimada: 15:25Marcar',
    );
    const cta = estimate?.querySelector<HTMLAnchorElement>('a[gfButton]');
    expect(cta?.getAttribute('href')).toBe('/marcar/espaco-exemplo?servico=srv-1');
    expect(cta?.getAttribute('aria-label')).toBe('Marcar Cabine 01');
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

  it('mostra estado indisponível e desativa ligações quando em manutenção', () => {
    fixture.componentRef.setInput('equipment', { ...baseEquipment, inMaintenance: true });
    fixture.componentRef.setInput('availability', {
      ...baseAvailability,
      inMaintenance: true,
      nextFreeStartsAtUtc: null,
      serviceId: null,
    });
    fixture.detectChanges();

    const badge = root().querySelector('[data-testid="equipment-status-badge"]');
    expect(badge?.textContent?.trim()).toBe('Temporariamente indisponível');
    expect(root().querySelector('a[href^="/marcar/"]')).toBeNull();
    expect(root().querySelector('article')?.classList.contains('hover:shadow-card-hover')).toBe(
      false,
    );
  });

  it('mostra Sem vagas hoje quando não há horário disponível', () => {
    fixture.componentRef.setInput('availability', {
      ...baseAvailability,
      nextFreeStartsAtUtc: null,
      serviceId: null,
    });
    fixture.detectChanges();

    expect(
      root().querySelector('[data-testid="equipment-status-badge"]')?.textContent?.trim(),
    ).toBe('Sem vagas hoje');
    expect(root().querySelector('[data-testid="equipment-estimate"]')?.textContent?.trim()).toBe(
      'Sem vagas hoje',
    );
  });
});
