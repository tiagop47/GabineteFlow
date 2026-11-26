import { HttpErrorResponse } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Observable, of, Subject, throwError } from 'rxjs';
import { Session } from '../../core/auth';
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
  const admin = {
    id: 'user',
    name: 'Operador',
    roles: ['Admin'],
    clinicId: 'clinic',
    clinicName: 'Gabinete',
    timeZone: 'Europe/Lisbon',
  };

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
    TestBed.inject(Session).user.set(admin);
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

    expect(input('type').querySelector('option[value="Consultation"]')?.textContent?.trim()).toBe(
      'Consulta',
    );
    expect(input('title').getAttribute('placeholder')).toContain('Consulta de rotina');
    const savedSpy = vi.spyOn(component.saved, 'emit');

    fill('title', 'Primeira Avaliação');
    fill('notes', 'Cliente refere dor na lombar.');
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
        notes: 'Cliente refere dor na lombar.',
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
    mount();
    await settle();

    expect(fixture.nativeElement.textContent).toContain('A carregar profissionais…');
    expect(fixture.nativeElement.textContent).not.toContain('Não tem profissionais');
    expect(button('Guardar Registo').disabled).toBe(true);
    fill('notes', 'Texto que o profissional acabou de escrever.');
    practitioners.next(mockPractitioners);
    practitioners.complete();
    await settle();

    expect(input('notes').value).toBe('Texto que o profissional acabou de escrever.');
    expect(button('Guardar Registo').disabled).toBe(false);
  });

  it('repete apenas por decisão do utilizador, com o mesmo conteúdo e chave após uma resposta perdida', async () => {
    const created: ClinicalRecord = {
      ...mockRecord,
      id: 'record-lost',
      type: 'Consultation',
      title: 'Primeira Avaliação',
      notes: 'Cliente refere dor na lombar.',
      diagnosis: 'Lombalgia',
      prescription: 'Repouso relativo',
      isConfidential: false,
      createdAt: new Date().toISOString(),
    };
    const stored = new Map<string, ClinicalRecord>();
    api.addClinicalRecord.mockImplementation((_, __, key: string) => {
      const existing = stored.get(key);
      if (existing) return of(existing);
      stored.set(key, created);
      return throwError(() => new HttpErrorResponse({ status: 0 }));
    });
    mount();
    await settle();

    const savedSpy = vi.spyOn(component.saved, 'emit');
    fill('title', 'Primeira Avaliação');
    fill('notes', 'Cliente refere dor na lombar.');
    fill('diagnosis', 'Lombalgia');
    fill('prescription', 'Repouso relativo');

    submit();
    await settle();

    expect(api.addClinicalRecord).toHaveBeenCalledTimes(1);
    expect(savedSpy).not.toHaveBeenCalled();
    expect(input('notes').closest('fieldset')?.disabled).toBe(true);
    button('Repetir o mesmo pedido').click();
    await settle();
    expect(api.addClinicalRecord).toHaveBeenCalledTimes(2);
    expect(api.addClinicalRecord.mock.calls[1]).toEqual(api.addClinicalRecord.mock.calls[0]);
    expect(stored.size).toBe(1);
    expect(api.clinicalTimeline).not.toHaveBeenCalled();
    expect(savedSpy).toHaveBeenCalledWith(created);
  });

  it('não repete uma criação incerta noutro gabinete', async () => {
    api.addClinicalRecord.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 0 })));
    mount();
    await settle();
    fill('title', 'Marcação');
    fill('notes', 'Rascunho');
    submit();
    await settle();
    TestBed.inject(Session).establishmentId.set('other-clinic');
    button('Repetir o mesmo pedido').click();
    await settle();
    expect(api.addClinicalRecord).toHaveBeenCalledTimes(1);
    expect(fixture.nativeElement.querySelector('[role="alert"]')?.textContent).toContain(
      'gabinete mudou',
    );
    expect(input('notes').value).toBe('Rascunho');
  });

  it('não confirma uma nota semelhante com outro diagnóstico e mantém o rascunho após falha na repetição', async () => {
    api.addClinicalRecord.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    api.clinicalTimeline.mockReturnValue(
      of([
        {
          ...mockRecord,
          type: 'Consultation',
          title: 'Primeira Avaliação',
          notes: 'Notas ainda por confirmar.',
          diagnosis: 'Outro diagnóstico',
          createdAt: new Date().toISOString(),
        },
      ]),
    );
    mount();
    await settle();
    const savedSpy = vi.spyOn(component.saved, 'emit');

    fill('title', 'Primeira Avaliação');
    fill('notes', 'Notas ainda por confirmar.');

    submit();
    await settle();

    expect(api.addClinicalRecord).toHaveBeenCalledTimes(1);
    const panel = fixture.nativeElement.querySelector('[role="alert"]') as HTMLElement;
    expect(panel.textContent).toContain('pode ter sido guardado');
    expect(input('notes').value).toBe('Notas ainda por confirmar.');
    expect(savedSpy).not.toHaveBeenCalled();
    expect(api.clinicalTimeline).not.toHaveBeenCalled();

    button('Repetir o mesmo pedido').click();
    await settle();

    expect(api.addClinicalRecord.mock.calls[1]).toEqual(api.addClinicalRecord.mock.calls[0]);
    expect(input('notes').value).toBe('Notas ainda por confirmar.');
    expect(button('Repetir o mesmo pedido').disabled).toBe(false);
    expect(fixture.nativeElement.querySelectorAll('[role="alert"]')).toHaveLength(1);
    expect(savedSpy).not.toHaveBeenCalled();
  });

  it.each(['Agenda.ReadOwn', 'Agenda.ReadTeam'])(
    'mostra e envia apenas o perfil próprio com %s, mesmo quando chega em segundo lugar',
    async (capability) => {
      api.practitioners.mockReturnValue(
        of([mockPractitioners[0], { ...mockPractitioners[1], active: true }]),
      );
      TestBed.inject(Session).user.set({
        ...admin,
        roles: ['Practitioner'],
        capabilities: [capability],
        practitionerId: 'practitioner-2',
      });
      mount();
      await settle();
      expect(
        Array.from((input('practitionerId') as HTMLSelectElement).options, (o) => o.value),
      ).toEqual(['practitioner-2']);
      fill('title', 'Marcação');
      fill('notes', 'Rascunho');
      submit();
      await settle();
      expect(api.addClinicalRecord).toHaveBeenCalledWith(
        'patient-1',
        expect.objectContaining({ practitionerId: 'practitioner-2' }),
        expect.any(String),
      );
    },
  );

  it('explica a revogação durante a edição e mantém as alterações por guardar', async () => {
    api.updateClinicalRecord.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 403 })),
    );
    mount(mockRecord);
    await settle();
    const saved = vi.spyOn(component.saved, 'emit');
    fill('notes', 'Rascunho por guardar');
    submit();
    await settle();
    expect(fixture.nativeElement.querySelector('[role="alert"]')?.textContent).toContain(
      'O pedido foi recusado',
    );
    expect(input('notes').value).toBe('Rascunho por guardar');
    expect(button('Atualizar Registo').disabled).toBe(false);
    expect(saved).not.toHaveBeenCalled();
  });

  it('distingue falha, nova leitura e vazio no catálogo', async () => {
    const pending = new Subject<Practitioner[]>();
    api.practitioners
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(pending);
    mount();
    await settle();
    expect(fixture.nativeElement.textContent).toContain(
      'Não foi possível carregar os profissionais',
    );
    button('Tentar novamente').click();
    await settle();
    expect(fixture.nativeElement.textContent).toContain('A carregar profissionais…');
    expect(fixture.nativeElement.textContent).not.toContain('Não tem profissionais');
    pending.next([]);
    await settle();
    expect(fixture.nativeElement.textContent).toContain('Não tem profissionais');
    expect(fixture.nativeElement.textContent).not.toContain('A carregar profissionais…');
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
    expect(fixture.nativeElement.querySelectorAll('button[type="submit"]')).toHaveLength(1);

    button('Usar a versão do servidor').click();
    await settle();
    expect(input('notes').value).toBe('Notas da outra pessoa.');

    button('Voltar ao meu rascunho').click();
    await settle();
    expect(input('notes').value).toBe('As minhas notas por guardar.');
    button('Cancelar').click();
    await settle();
    expect(fixture.nativeElement.textContent).toContain('será perdido');
    button('Continuar a editar').click();
    await settle();

    api.updateClinicalRecord.mockReturnValue(of({ ...mockRecord, version: 3 }));
    submit();
    await settle();

    expect(api.updateClinicalRecord).toHaveBeenLastCalledWith(
      'patient-1',
      'record-1',
      expect.objectContaining({ version: 2, notes: 'As minhas notas por guardar.' }),
    );
  });

  it('mostra progresso no único botão de gravação do conflito e impede cliques repetidos', async () => {
    const latest = { ...mockRecord, version: 2, notes: 'Notas do servidor.' };
    const pending = new Subject<ClinicalRecord>();
    api.updateClinicalRecord
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 412 })))
      .mockReturnValueOnce(pending);
    api.clinicalTimeline.mockReturnValue(of([latest]));
    mount(mockRecord);
    await settle();
    fill('notes', 'Rascunho');
    submit();
    await settle();

    const save = button('Guardar a minha versão');
    save.click();
    save.click();
    await settle();
    expect(fixture.nativeElement.querySelectorAll('button[type="submit"]')).toHaveLength(1);
    expect(save.textContent).toContain('A guardar…');
    expect(save.disabled).toBe(true);
    expect(save.getAttribute('aria-busy')).toBe('true');
    expect(save.classList.contains('disabled:opacity-100')).toBe(true);
    expect(api.updateClinicalRecord).toHaveBeenCalledTimes(2);
    pending.error(new HttpErrorResponse({ status: 503 }));
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(save.disabled).toBe(false);
    });
    expect(save.textContent).toContain('Guardar a minha versão');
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
    fill('title', 'Marcação');
    fill('notes', 'Notas');
    fill(field, 'a'.repeat(size));
    submit();
    await settle();
    expect(api.addClinicalRecord).not.toHaveBeenCalled();
    const el = input(field);
    expect(el.getAttribute('aria-invalid')).toBe('true');
    const describedBy = el.getAttribute('aria-describedby');
    expect(describedBy).toBeTruthy();
    expect(fixture.nativeElement.querySelector(`[id="${describedBy}"]`)?.textContent).toContain(
      'exceder',
    );
  });

  it('associa cada erro ao respetivo campo e foca o primeiro inválido', async () => {
    mount();
    await settle();

    const title = input('title');
    const notes = input('notes');
    const dialog = title.closest('dialog')!;
    dialog.open = true;
    const focus = title.focus.bind(title);
    const focusSpy = vi.spyOn(title, 'focus').mockImplementation(() => {
      expect(dialog.open).toBe(true);
      expect(
        document.getElementById(title.getAttribute('aria-describedby') ?? '')?.textContent,
      ).toContain('Indique o título');
      focus();
    });
    submit();
    await settle();

    expect(api.addClinicalRecord).not.toHaveBeenCalled();
    expect(focusSpy).toHaveBeenCalledTimes(1);
    for (const [field, name, error] of [
      [title, 'Título / Resumo', 'Indique o título.'],
      [notes, 'Notas Clínicas / Evolução', 'Indique as notas clínicas.'],
    ] as const) {
      expect(dialog.querySelector(`label[for="${field.id}"]`)?.textContent.trim()).toBe(name);
      expect(
        document.getElementById(field.getAttribute('aria-describedby') ?? '')?.textContent?.trim(),
      ).toBe(error);
    }
    expect(title.getAttribute('aria-invalid')).toBe('true');
    expect(notes.getAttribute('aria-invalid')).toBe('true');
    expect(input('diagnosis').getAttribute('aria-invalid')).toBeNull();
    expect(document.activeElement).toBe(title);
    // Per-field errors are linked, not live regions re-announced on each keystroke.
    expect(fixture.nativeElement.querySelectorAll('.field-error[role="alert"]')).toHaveLength(0);
    dialog.open = false;
  });

  it('gera nova chave após rejeição inicial e mantém a chave após respostas incertas sucessivas', async () => {
    api.addClinicalRecord
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 400 })))
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 408 })))
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(of(mockRecord));
    mount();
    await settle();

    fill('title', 'Evolução clínica');
    fill('notes', 'Sem dor após sessão.');

    submit();
    await settle();
    const firstKey = api.addClinicalRecord.mock.calls[0][2];
    submit();
    await settle();
    expect(fixture.nativeElement.textContent).toContain('pode ter sido guardado');
    const secondKey = api.addClinicalRecord.mock.calls[1][2];
    expect(secondKey).not.toBe(firstKey);
    button('Repetir o mesmo pedido').click();
    await settle();
    button('Repetir o mesmo pedido').click();
    await settle();
    expect(api.addClinicalRecord.mock.calls.slice(1).map((call) => call[2])).toEqual([
      secondKey,
      secondKey,
      secondKey,
    ]);
  });
});
