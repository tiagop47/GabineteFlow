import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting, HttpTestingController } from '@angular/common/http/testing';
import { Session } from '../../core/auth';
import { Communications } from './communications';

describe('Segurança de comunicações', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      imports: [Communications],
      providers: [provideHttpClient(), provideHttpClientTesting(), { provide: Session, useValue: { hasModule: () => true } }],
    });
  });
  afterEach(() => { vi.clearAllTimers(); vi.useRealTimers(); });

  it('repetir testes e campanhas nunca cria entregas, agendamentos ou automações', () => {
    const component = TestBed.createComponent(Communications).componentInstance;
    const logs = component['logs']();
    const campaigns = component['campaigns']();
    component['newCampaignForm'].patchValue({ title: 'Must never be sent', message: 'Never send' });
    for (let i = 0; i < 20; i++) {
      component.simulateSend();
      component.submitNewCampaign();
      component.toggleRule('rule-sms-24h');
    }
    expect(component['logs']()).toBe(logs);
    expect(component['campaigns']()).toBe(campaigns);
    expect(component['automations']().every(rule => !rule.enabled)).toBe(true);
    expect(component['feedbackMessage']()).toContain('bloqueadas');
  });

  it('inicia sem dados fictícios de campanhas ou registos e com módulo ativo', () => {
    const fixture = TestBed.createComponent(Communications);
    fixture.detectChanges();
    TestBed.inject(HttpTestingController).expectOne('/api/communications/summary').flush({
      clinicId: '00000000-0000-0000-0000-000000000001',
      clinicName: 'Sede Lisboa',
      totalPatients: 520,
      patientsWithPhone: 502,
      patientsWithEmail: 19,
      attendanceRate: 89.3,
      confirmedAppointments: 15,
      previewContext: {
        nomePaciente: 'Maria Santos',
        nomeGabinete: 'Sede Lisboa',
        servico: 'Consulta Geral',
        profissional: 'Dr. Silva'
      }
    });
    fixture.detectChanges();

    const component = fixture.componentInstance;
    expect(component['campaigns']().length).toBe(0);
    expect(component['logs']().length).toBe(0);

    const banner = fixture.nativeElement.querySelector('[role="status"]');
    expect(banner).toBeNull();

    const badge = fixture.nativeElement.querySelector('.active-badge') as HTMLElement;
    expect(badge.textContent).toContain('MÓDULO ATIVO');
  });
});
