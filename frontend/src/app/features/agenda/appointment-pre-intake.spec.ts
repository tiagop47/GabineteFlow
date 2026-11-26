import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Session } from '../../core/auth';
import { AppointmentPreIntake, ClinicalPreIntakeView } from './appointment-pre-intake';

describe('Pré-ficha clínica na marcação', () => {
  let http: HttpTestingController;

  const view: ClinicalPreIntakeView = {
    id: 'pre-1',
    appointmentId: 'appointment-1',
    patientId: 'patient-1',
    mainReason: 'Dor lombar',
    allergiesOrContraindications: 'Penicilina',
    currentMedicationOrConditions: null,
    additionalNotes: 'Prefere manhãs.',
    consentAcceptedAtUtc: '2030-01-01T09:00:00Z',
    consentVersion: 'pre-intake-art9-v1',
    submittedAtUtc: '2030-01-01T09:00:00Z',
    updatedAtUtc: '2030-01-01T10:30:00Z',
  };

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [AppointmentPreIntake],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(Session).user.set({
      id: 'admin',
      name: 'Admin',
      roles: ['Admin'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'UTC',
    });
  });

  afterEach(() => {
    http.verify();
    vi.restoreAllMocks();
  });

  async function render(appointmentId = 'appointment-1') {
    const fixture = TestBed.createComponent(AppointmentPreIntake);
    fixture.componentRef.setInput('appointmentId', appointmentId);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  it('renderiza campos preenchidos, omite nulos, copia e mostra confirmação', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { writeText },
    });

    const fixture = await render();
    const req = http.expectOne('/api/appointments/appointment-1/pre-intake');
    expect(req.request.method).toBe('GET');
    req.flush(view);
    await fixture.whenStable();
    fixture.detectChanges();

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text).toContain('Pré-ficha preenchida pelo cliente');
    expect(text).toContain('Consentimento Art. 9.º registado');
    expect(text).toContain('Motivo principal');
    expect(text).toContain('Dor lombar');
    expect(text).toContain('Alergias ou contraindicações');
    expect(text).toContain('Penicilina');
    expect(text).toContain('Observações adicionais');
    expect(text).toContain('Prefere manhãs.');
    expect(text).not.toContain('Medicação atual ou condições');

    const button = (fixture.nativeElement as HTMLElement).querySelector(
      '[data-copy-pre-intake]',
    ) as HTMLButtonElement;
    expect(button).toBeTruthy();
    button.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(writeText).toHaveBeenCalledTimes(1);
    const copied = writeText.mock.calls[0][0] as string;
    expect(copied).toContain('Pré-ficha preenchida pelo cliente');
    expect(copied).toContain('Motivo principal:');
    expect(copied).toContain('Dor lombar');
    expect(copied).toContain('Alergias ou contraindicações:');
    expect(copied).toContain('Penicilina');
    expect(copied).toContain('Observações adicionais:');
    expect(copied).toContain('Prefere manhãs.');
    expect(copied).not.toContain('Medicação atual ou condições');

    const status = (fixture.nativeElement as HTMLElement).querySelector('[role="status"]');
    expect(status?.textContent).toContain('Pré-ficha copiada para a área de transferência.');
  });

  it('não renderiza nada quando a resposta é 204 No Content', async () => {
    const fixture = await render();
    http.expectOne('/api/appointments/appointment-1/pre-intake').flush(null, {
      status: 204,
      statusText: 'No Content',
    });
    await fixture.whenStable();
    fixture.detectChanges();

    expect((fixture.nativeElement as HTMLElement).querySelector('[data-pre-intake]')).toBeNull();
    expect((fixture.nativeElement as HTMLElement).textContent?.trim()).toBe('');
  });

  it('oculta silenciosamente em 403/404 sem erro ruidoso', async () => {
    for (const status of [403, 404]) {
      const fixture = await render(`appointment-${status}`);
      http
        .expectOne(`/api/appointments/appointment-${status}/pre-intake`)
        .flush({ message: 'nope' }, { status, statusText: 'Error' });
      await fixture.whenStable();
      fixture.detectChanges();

      expect((fixture.nativeElement as HTMLElement).querySelector('[data-pre-intake]')).toBeNull();
      expect((fixture.nativeElement as HTMLElement).textContent).not.toContain('nope');
      fixture.destroy();
    }
  });

  it('cancela o pedido anterior ao mudar appointmentId e só renderiza a resposta mais recente', async () => {
    const fixture = await render('appointment-A');
    const reqA = http.expectOne('/api/appointments/appointment-A/pre-intake');

    fixture.componentRef.setInput('appointmentId', 'appointment-B');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(reqA.cancelled).toBe(true);

    const reqB = http.expectOne('/api/appointments/appointment-B/pre-intake');
    reqB.flush({
      ...view,
      id: 'pre-B',
      appointmentId: 'appointment-B',
      mainReason: 'Motivo B',
    });
    await fixture.whenStable();
    fixture.detectChanges();

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text).toContain('Motivo B');
    expect(text).not.toContain('Dor lombar');
  });

  it('usa fallback de cópia dentro do host e mostra erro acessível quando também falha', async () => {
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: undefined,
    });

    const fixture = await render();
    http.expectOne('/api/appointments/appointment-1/pre-intake').flush(view);
    await fixture.whenStable();
    fixture.detectChanges();

    const status = (fixture.nativeElement as HTMLElement).querySelector('[role="status"]');
    expect(status).toBeTruthy();
    expect(status?.textContent?.trim()).toBe('');

    const host = fixture.nativeElement as HTMLElement;
    const execCommand = vi.fn(() => {
      expect(host.querySelector('textarea')).toBeTruthy();
      return true;
    });
    Object.defineProperty(document, 'execCommand', {
      configurable: true,
      value: execCommand,
    });

    const button = host.querySelector('[data-copy-pre-intake]') as HTMLButtonElement;
    button.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(execCommand).toHaveBeenCalledWith('copy');
    expect(host.querySelector('[role="status"]')?.textContent).toContain(
      'Pré-ficha copiada para a área de transferência.',
    );
    expect(host.querySelector('textarea')).toBeNull();

    const execCommandFail = vi.fn(() => false);
    Object.defineProperty(document, 'execCommand', {
      configurable: true,
      value: execCommandFail,
    });
    button.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(host.querySelector('[role="status"]')?.textContent).toContain(
      'Não foi possível copiar automaticamente. Selecione e copie o texto manualmente.',
    );
  });
});
