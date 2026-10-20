import { ComponentFixture, TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { ClinicalRecord, Practitioner } from '../../core/models';
import { Dialog } from '../../shared/dialog';
import { ClinicalRecordEditor } from './clinical-record-editor';

describe('ClinicalRecordEditor', () => {
  let fixture: ComponentFixture<ClinicalRecordEditor>;
  let component: ClinicalRecordEditor;

  const mockPractitioners: Practitioner[] = [
    { id: 'practitioner-1', name: 'Dra. Ana Silva', active: true },
    { id: 'practitioner-2', name: 'Dr. João Santos', active: false },
  ];

  const mockRecord: ClinicalRecord = {
    version: 1,
    id: 'record-1',
    patientId: 'patient-1',
    appointmentId: null,
    practitionerId: 'practitioner-1',
    practitionerName: 'Dra. Ana Silva',
    type: 'Evolution',
    title: 'Sessão de Fisioterapia #3',
    notes: 'Mobilidade articular melhorada em 20%.',
    diagnosis: 'Ombro congelado',
    prescription: 'Exercícios pendulares 3x/dia',
    isConfidential: true,
    recordedAt: '2026-10-17T15:00:00Z',
    createdAt: '2026-10-17T15:00:00Z',
    updatedAt: null,
  };

  const api = {
    practitioners: vi.fn(),
    addClinicalRecord: vi.fn(),
    updateClinicalRecord: vi.fn(),
  };

  beforeEach(() => {
    api.practitioners.mockReturnValue(of(mockPractitioners));
    api.addClinicalRecord.mockReturnValue(of(mockRecord));
    api.updateClinicalRecord.mockReturnValue(of(mockRecord));

    vi.spyOn(Dialog.prototype, 'ngAfterViewInit').mockImplementation(() => {});

    TestBed.configureTestingModule({
      imports: [ClinicalRecordEditor],
      providers: [{ provide: ClinicApi, useValue: api }],
    });
  });

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
    vi.clearAllMocks();
  });

  function mount(initialRecord: ClinicalRecord | null = null): void {
    fixture = TestBed.createComponent(ClinicalRecordEditor);
    component = fixture.componentInstance;
    fixture.componentRef.setInput('patientId', 'patient-1');
    if (initialRecord) {
      fixture.componentRef.setInput('initialRecord', initialRecord);
    }
    fixture.detectChanges();
  }

  function input(name: string): HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement {
    const el = fixture.nativeElement.querySelector(`[formcontrolname="${name}"]`);
    expect(el).not.toBeNull();
    return el;
  }

  function fill(name: string, value: string): void {
    const el = input(name);
    el.value = value;
    el.dispatchEvent(new Event(el.tagName === 'SELECT' ? 'change' : 'input'));
    fixture.detectChanges();
  }

  it('inicializa com os profissionais ativos e submete um novo registo com sucesso', async () => {
    mount();
    await fixture.whenStable();
    fixture.detectChanges();

    const savedSpy = vi.spyOn(component.saved, 'emit');

    fill('title', 'Primeira Avaliação');
    fill('notes', 'Paciente refere dor na lombar.');
    fill('diagnosis', 'Lombalgia');
    fill('prescription', 'Repouso relativo');

    const submitBtn = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('button'),
    ).find((b) => b.type === 'submit');
    expect(submitBtn).toBeDefined();
    submitBtn!.click();

    await fixture.whenStable();

    expect(api.addClinicalRecord).toHaveBeenCalledWith('patient-1', {
      practitionerId: 'practitioner-1',
      type: 'Consultation',
      title: 'Primeira Avaliação',
      notes: 'Paciente refere dor na lombar.',
      diagnosis: 'Lombalgia',
      prescription: 'Repouso relativo',
      isConfidential: false,
    });
    expect(savedSpy).toHaveBeenCalledWith(mockRecord);
  });

  it('preenche o formulário para edição e atualiza o registo', async () => {
    mount(mockRecord);
    await fixture.whenStable();
    fixture.detectChanges();

    const savedSpy = vi.spyOn(component.saved, 'emit');

    expect(input('title').value).toBe('Sessão de Fisioterapia #3');
    expect(input('notes').value).toBe('Mobilidade articular melhorada em 20%.');
    expect(input('diagnosis').value).toBe('Ombro congelado');
    expect(input('prescription').value).toBe('Exercícios pendulares 3x/dia');

    fill('notes', 'Nova nota de evolução atualizada.');

    const submitBtn = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('button'),
    ).find((b) => b.type === 'submit');
    submitBtn!.click();

    await fixture.whenStable();

    expect(api.updateClinicalRecord).toHaveBeenCalledWith('patient-1', 'record-1', {
      version: 1,
      type: 'Evolution',
      title: 'Sessão de Fisioterapia #3',
      notes: 'Nova nota de evolução atualizada.',
      diagnosis: 'Ombro congelado',
      prescription: 'Exercícios pendulares 3x/dia',
      isConfidential: true,
    });
    expect(savedSpy).toHaveBeenCalledWith(mockRecord);
  });
  it.each([
    ['title', 151],
    ['notes', 4001],
    ['diagnosis', 251],
  ] as const)('recusa %s acima do limite do servidor', async (field, size) => {
    mount();
    await fixture.whenStable();
    fill('title', 'Consulta');
    fill('notes', 'Notas');
    fill(field, 'a'.repeat(size));
    const submit = (fixture.nativeElement as HTMLElement).querySelector(
      'button[type="submit"]',
    ) as HTMLButtonElement;
    submit.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.addClinicalRecord).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('[role="alert"]')).not.toBeNull();
  });
});
