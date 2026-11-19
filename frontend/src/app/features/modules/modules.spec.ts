import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Session } from '../../core/auth';
import { Modules } from './modules';

describe('Módulos da organização', () => {
  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
    TestBed.configureTestingModule({
      imports: [Modules],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: Session, useValue: { user: { update: vi.fn() } } },
      ],
    });
  });
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('distingue falha de leitura de lista vazia e repete só a consulta', async () => {
    const fixture = TestBed.createComponent(Modules);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    http
      .expectOne('/api/modules')
      .flush({ title: 'Indisponível' }, { status: 503, statusText: 'Service Unavailable' });
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.textContent).toContain('Não foi possível verificar as licenças');
    expect(element.textContent).not.toContain('A verificar licenças…');
    const retry = Array.from(element.querySelectorAll('button')).find((button) =>
      button.textContent?.includes('Tentar novamente'),
    );
    expect(retry).toBeDefined();

    retry!.click();
    fixture.detectChanges();
    http.expectOne('/api/modules').flush([
      { code: 'Communications', name: 'Comunicações', dependencies: [], licensed: true },
      { code: 'SmartScheduling', name: 'Agenda inteligente', dependencies: [], licensed: false },
    ]);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element.textContent).toContain('Comunicações');
    expect(element.textContent).not.toContain('Não foi possível verificar as licenças');
    expect(element.textContent).not.toContain('Agenda inteligente');
  });

  it('apresenta a lista quando a leitura termina sem licenças registadas', async () => {
    const fixture = TestBed.createComponent(Modules);
    fixture.detectChanges();
    TestBed.inject(HttpTestingController).expectOne('/api/modules').flush([]);
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.textContent).not.toContain('Não foi possível verificar as licenças');
    expect(element.textContent).not.toContain('A verificar licenças…');
    expect(element.textContent).toContain('Sem módulos registados');
  });

  it('apresenta descrições e traduz dependências técnicas para português', async () => {
    const fixture = TestBed.createComponent(Modules);
    fixture.detectChanges();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/modules')
      .flush([
        { code: 'Core', name: 'Base', dependencies: [], licensed: true },
        { code: 'OnlineBooking', name: 'Marcação online', dependencies: ['Core'], licensed: true },
        { code: 'Reports', name: 'Relatórios', dependencies: ['Core'], licensed: false },
      ]);
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.textContent).toContain('Marcação online');
    expect(element.textContent).toContain('Requer: Base');
    expect(element.textContent).not.toContain('Requer: Core');
    expect(element.textContent).toContain('Ativo');
    expect(element.textContent).toContain('Não subscrito');
    expect(element.textContent).toContain('Página pública de agendamento');
  });
});
