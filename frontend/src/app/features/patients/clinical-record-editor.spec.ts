import { HttpErrorResponse } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Observable, of, Subject, throwError } from 'rxjs';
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
    clinicalTimeline: vi.fn(),
    addClinicalRecord: vi.fn(),
    updateClinicalRecord: vi.fn(),
  };

  beforeEach(() => {
    api.practitioners.mockReturnValue(of(mockPractitioners));
    api.clinicalTimeline.mockReturnValue(of([]));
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

  function button(label: string): HTMLButtonElement {
    const match = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('button'),
    ).find((b) => b.textContent?.includes(label));
    expect(match).toBeDefined();
    return match as HTMLButtonElement;
  }

  function submit(): void {
    const button = (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>(
      'button[type="submit"]',
    );
    expect(button).not.toBeNull();
    button!.click();
  }

  async function settle(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  it('inicializa com os profissionais ativos e submete um novo registo com sucesso', async () => {
    mount();
    await settle();

    const savedSpy = vi.spyOn(component.saved, 'emit');

    fill('title', 'Primeira Avaliação');
    fill('notes', 'Paciente refere dor na lombar.');
    fill('diagnosis', 'Lombalgia');
    fill('prescription', 'Repouso relativo');

    submit();
    await settle();

    expect(api.addClinicalRecord).toHaveBeenCalledWith(
      'patient-1',
      {
        practitionerId: 'practitioner-1',
        type: 'Consultation',
        title: 'Primeira Avaliação',
        notes: 'Paciente refere dor na lombar.',
        diagnosis: 'Lombalgia',
        prescription: 'Repouso relativo',
        isConfidential: false,
      },
      expect.any(String),
    );
    expect(savedSpy).toHaveBeenCalledWith(mockRecord);
  });

  it('preenche o formulário para edição e atualiza o registo', async () => {
    mount(mockRecord);
    await settle();

    const savedSpy = vi.spyOn(component.saved, 'emit');

    expect(input('title').value).toBe('Sessão de Fisioterapia #3');
    expect(input('notes').value).toBe('Mobilidade articular melhorada em 20%.');
    expect(input('diagnosis').value).toBe('Ombro congelado');
    expect(input('prescription').value).toBe('Exercícios pendulares 3x/dia');

    fill('notes', 'Nova nota de evolução atualizada.');

    submit();
    await settle();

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

  it('não substitui o texto introduzido enquanto os profissionais carregam', async () => {
    const practitioners = new Subject<Practitioner[]>();
    api.practitioners.mockReturnValue(practitioners as Observable<Practitioner[]>);
    mount(mockRecord);
    await settle();

    fill('notes', 'Texto que o profissional acabou de escrever.');
    practitioners.next(mockPractitioners);
    practitioners.complete();
    await settle();

    expect(input('notes').value).toBe('Texto que o profissional acabou de escrever.');
  });

  it('não repete a criação quando a resposta se perde e o registo chegou ao servidor', async () => {
    const created: ClinicalRecord = {
      ...mockRecord,
      id: 'record-lost',
      type: 'Consultation',
      title: 'Primeira Avaliação',
      notes: 'Paciente refere dor na lombar.',
      diagnosis: 'Lombalgia',
      prescription: 'Repouso relativo',
      isConfidential: false,
      createdAt: new Date().toISOString(),
    };
    api.addClinicalRecord.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 0 })));
    api.clinicalTimeline.mockReturnValue(of([created]));
    mount();
    await settle();

    const savedSpy = vi.spyOn(component.saved, 'emit');
    fill('title', 'Primeira Avaliação');
    fill('notes', 'Paciente refere dor na lombar.');
    fill('diagnosis', 'Lombalgia');
    fill('prescription', 'Repouso relativo');

    submit();
    await settle();

    expect(api.addClinicalRecord).toHaveBeenCalledTimes(1);
    expect(api.clinicalTimeline).toHaveBeenCalledWith('patient-1');
    expect(savedSpy).toHaveBeenCalledWith(created);
  });

  it('mantém o registo por guardar quando não consegue confirmar e só tenta de novo após verificação', async () => {
    api.addClinicalRecord.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    mount();
    await settle();

    fill('title', 'Primeira Avaliação');
    fill('notes', 'Notas ainda por confirmar.');

    submit();
    await settle();

    expect(api.addClinicalRecord).toHaveBeenCalledTimes(1);
    const panel = fixture.nativeElement.querySelector('[role="alert"]') as HTMLElement;
    expect(panel.textContent).toContain('pode ter sido guardado');
    expect(input('notes').value).toBe('Notas ainda por confirmar.');

    button('Verificar se ficou guardado').click();
    await settle();

    expect(api.addClinicalRecord).toHaveBeenCalledTimes(1);
    expect(fixture.nativeElement.textContent).toContain('não encontrou o registo');
  });

  it('resolve a versão obsoleta conservando as duas versões em memória', async () => {
    const latest: ClinicalRecord = { ...mockRecord, version: 2, notes: 'Notas da outra pessoa.' };
    api.updateClinicalRecord.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 412 })),
    );
    api.clinicalTimeline.mockReturnValue(of([latest]));
    mount(mockRecord);
    await settle();

    fill('notes', 'As minhas notas por guardar.');

    submit();
    await settle();

    expect(api.updateClinicalRecord).toHaveBeenCalledTimes(1);
    expect(fixture.nativeElement.textContent).toContain('alterado por outra pessoa');

    button('Usar a versão do servidor').click();
    await settle();
    expect(input('notes').value).toBe('Notas da outra pessoa.');

    button('Voltar ao meu rascunho').click();
    await settle();
    expect(input('notes').value).toBe('As minhas notas por guardar.');

    api.updateClinicalRecord.mockReturnValue(of({ ...mockRecord, version: 3 }));
    submit();
    await settle();

    expect(api.updateClinicalRecord).toHaveBeenLastCalledWith(
      'patient-1',
      'record-1',
      expect.objectContaining({ version: 2, notes: 'As minhas notas por guardar.' }),
    );
  });

  it('trata como guardada a atualização cuja resposta se perdeu', async () => {
    const latest: ClinicalRecord = { ...mockRecord, version: 2, notes: 'As minhas notas.' };
    api.updateClinicalRecord.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 412 })),
    );
    api.clinicalTimeline.mockReturnValue(of([latest]));
    mount(mockRecord);
    await settle();

    const savedSpy = vi.spyOn(component.saved, 'emit');
    fill('notes', 'As minhas notas.');

    submit();
    await settle();

    expect(savedSpy).toHaveBeenCalledWith(latest);
    expect(fixture.nativeElement.textContent).not.toContain('alterado por outra pessoa');
  });

  it('confirma o fecho quando há texto por guardar', async () => {
    mount();
    await settle();

    const closedSpy = vi.spyOn(component.closed, 'emit');
    fill('notes', 'Notas por guardar.');

    button('Cancelar').click();
    await settle();

    expect(closedSpy).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('será perdido');

    button('Descartar e fechar').click();
    await settle();

    expect(closedSpy).toHaveBeenCalledTimes(1);
  });

  it('fecha sem confirmação quando nada foi alterado', async () => {
    mount();
    await settle();

    const closedSpy = vi.spyOn(component.closed, 'emit');
    button('Cancelar').click();
    await settle();

    expect(closedSpy).toHaveBeenCalledTimes(1);
    expect(fixture.nativeElement.textContent).not.toContain('será perdido');
  });

  it.each([
    ['title', 151],
    ['notes', 4001],
    ['diagnosis', 251],
  ] as const)('recusa %s acima do limite do servidor', async (field, size) => {
    mount();
    await settle();
    fill('title', 'Consulta');
    fill('notes', 'Notas');
    fill(field, 'a'.repeat(size));
    submit();
    await settle();
    expect(api.addClinicalRecord).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('[role="alert"]')).not.toBeNull();
  });

  it('envia e reutiliza a mesma Idempotency-Key após resultado incerto (408/503) e gera nova chave após rejeição 400', async () => {
    api.addClinicalRecord
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 408 })))
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 400 })))
      .mockReturnValueOnce(of(mockRecord));
    mount();
    await settle();

    fill('title', 'Evolução clínica');
    fill('notes', 'Sem dor após sessão.');

    submit();
    await settle();
    expect(fixture.nativeElement.textContent).toContain('pode ter sido guardado');
    const firstKey = api.addClinicalRecord.mock.calls[0][2];
    expect(typeof firstKey).toBe('string');

    // Retry with the same payload reuses the exact same key.
    submit();
    await settle();
    expect(api.addClinicalRecord.mock.calls[1][2]).toBe(firstKey);

    // After a definite 400 rejection, the next submit gets a fresh key.
    submit();
    await settle();
    const thirdKey = api.addClinicalRecord.mock.calls[2][2];
    expect(thirdKey).not.toBe(firstKey);
  });
});
