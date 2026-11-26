import { ComponentFixture, TestBed } from '@angular/core/testing';
import { PublicAvailability } from './public-availability';
import { PublicSlot } from './online-booking-api';

describe('Cartões públicos de disponibilidade', () => {
  let fixture: ComponentFixture<PublicAvailability>;
  const slot: PublicSlot = {
    practitionerId: 'ana',
    practitionerName: 'Ana Silva',
    startsAt: '2026-11-15T11:00:00Z',
    endsAt: '2026-11-15T11:30:00Z',
  };
  beforeEach(() => {
    TestBed.configureTestingModule({ imports: [PublicAvailability] });
    fixture = TestBed.createComponent(PublicAvailability);
    fixture.componentRef.setInput('people', [{ id: 'ana', name: 'Ana Silva' }]);
    fixture.componentRef.setInput('slots', [slot]);
    fixture.componentRef.setInput('day', '2026-11-15');
    fixture.componentRef.setInput('timeZone', 'Atlantic/Azores');
    fixture.detectChanges();
  });
  afterEach(() => fixture.destroy());

  it('ordena por instante mesmo com offsets distintos e mostra horas no fuso do gabinete', () => {
    fixture.componentRef.setInput('slots', [
      slot,
      { ...slot, startsAt: '2026-11-15T11:30:00+01:00', endsAt: '2026-11-15T12:00:00+01:00' },
    ]);
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('09:30–10:00');
    expect(fixture.nativeElement.textContent).toContain('Domingo, 15 de novembro');
    expect(fixture.nativeElement.querySelector('button').getAttribute('aria-label')).toContain(
      'Ana Silva',
    );
  });

  it('mostra o profissional e a etiqueta de estado na vaga de equipamento', () => {
    const equipmentSlot = { ...slot, equipmentId: 'laser' };
    const selected = vi.fn();
    fixture.componentInstance.selected.subscribe(selected);
    fixture.componentRef.setInput('groupBy', 'equipment');
    fixture.componentRef.setInput('people', [
      { id: 'laser', name: 'Laser', imageUrl: 'https://externo.invalid/laser.png' },
    ]);
    fixture.componentRef.setInput('slots', [equipmentSlot]);
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('gf-public-media img')).toBeNull();
    expect(root.querySelector('gf-public-media .aspect-video .public-tone-0')).not.toBeNull();
    expect(root.querySelector('.shadow-public-pill .bg-success')).not.toBeNull();
    expect(root.querySelector('article')?.textContent).toContain('Ana Silva');
    const button = root.querySelector('button')!;
    expect(button.getAttribute('aria-label')).toContain('Pedir este horário com Ana Silva · Laser');
    button.click();
    expect(selected).toHaveBeenCalledExactlyOnceWith(equipmentSlot);
  });

  it('omite próximas vagas e botões quando showNextSlots é falso', () => {
    fixture.componentRef.setInput('showNextSlots', false);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('#availability-title')?.textContent?.trim()).toBe(
      'Profissional selecionado',
    );
    expect(root.textContent).toContain('Ana Silva');
    expect(root.textContent).not.toContain('Próxima vaga neste dia');
    expect(root.textContent).not.toContain('Sem vagas neste dia');
    expect(root.textContent).not.toContain('15 de novembro');
    expect(root.querySelector('button')).toBeNull();
  });

  it('só apresenta as pessoas publicadas, mesmo que a leitura contenha outras vagas', () => {
    fixture.componentRef.setInput('slots', [
      { ...slot, practitionerId: 'outro', practitionerName: 'Outro' },
    ]);
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelectorAll('article')).toHaveLength(1);
    expect(fixture.nativeElement.textContent).not.toContain('Outro');
    expect(fixture.nativeElement.textContent).toContain('Sem vagas neste dia');
    expect(fixture.nativeElement.querySelector('button')).toBeNull();
  });

  it('mostra apenas imagens públicas da própria origem e recusa URLs externas ou ativas', () => {
    for (const imageUrl of [
      'https://externo.invalid/foto.jpg',
      'data:image/svg+xml,test',
      'javascript:alert(1)',
      '/api/team/private-photo',
    ]) {
      fixture.componentRef.setInput('people', [{ id: 'ana', name: 'Ana Silva', imageUrl }]);
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('img'), imageUrl).toBeNull();
      expect(fixture.nativeElement.textContent).toContain('AS');
    }
    fixture.componentRef.setInput('people', [
      { id: 'ana', name: 'Ana Silva', imageUrl: '/api/public/booking/gabinete/images/ana' },
    ]);
    fixture.detectChanges();
    const image = fixture.nativeElement.querySelector('img') as HTMLImageElement;
    expect(image).not.toBeNull();
    expect(image.alt).toBe('');
    expect(image.getAttribute('referrerpolicy')).toBe('no-referrer');
    image.dispatchEvent(new Event('error'));
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('img')).toBeNull();
    expect(fixture.nativeElement.textContent).toContain('AS');
    fixture.componentRef.setInput('people', [
      { id: 'ana', name: 'Ana Silva', imageUrl: '/api/public/booking/gabinete/images/nova' },
    ]);
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('img')).not.toBeNull();
  });

  it('oculta vagas anteriores durante carga ou falha e só emite a seleção por ação explícita', () => {
    const selected = vi.fn();
    fixture.componentInstance.selected.subscribe(selected);
    for (const state of ['loading', 'failed']) {
      fixture.componentRef.setInput(state, true);
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('button')).toBeNull();
      expect(fixture.nativeElement.textContent).not.toContain('Próxima vaga');
      expect(fixture.nativeElement.textContent).not.toContain('Sem vagas');
      fixture.componentRef.setInput(state, false);
    }
    fixture.detectChanges();
    expect(selected).not.toHaveBeenCalled();
    fixture.nativeElement.querySelector('button').click();
    expect(selected).toHaveBeenCalledExactlyOnceWith(slot);
  });
});
