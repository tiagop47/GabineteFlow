import { WritableSignal, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Subject, of, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Patient } from '../../core/models';
import { PatientSelectionHost, SalesPatientsStore } from './sales-patients.store';

const patient = (id: string, name = 'Ana Silva', active = true): Patient => ({
  id,
  name,
  email: null,
  phone: null,
  taxNumber: null,
  active,
});

describe('SalesPatientsStore', () => {
  const api = { patients: vi.fn(), createPatient: vi.fn() };
  let store: SalesPatientsStore;
  let busy: WritableSignal<boolean>;
  let frozen: WritableSignal<boolean>;
  let choose: ReturnType<typeof vi.fn<(patient: Patient | null) => void>>;

  beforeEach(() => {
    vi.resetAllMocks();
    TestBed.configureTestingModule({
      providers: [SalesPatientsStore, { provide: ClinicApi, useValue: api }],
    });
    store = TestBed.inject(SalesPatientsStore);
    busy = signal(false);
    frozen = signal(false);
    choose = vi.fn<(patient: Patient | null) => void>();
    const host: PatientSelectionHost = { busy, frozen, choose };
    store.attach(host);
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('debounces the search, keeps only active patients and clears the flag', async () => {
    api.patients.mockReturnValue(of([patient('p1'), patient('p2', 'Inativo', false)]));
    vi.useFakeTimers();
    store.searchPatients('Ana');
    expect(store.searchingPatients()).toBe(true);
    expect(api.patients).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(250);
    expect(api.patients).toHaveBeenCalledWith('Ana');
    expect(store.patientResults()).toEqual([patient('p1')]);
    expect(store.searchingPatients()).toBe(false);
  });

  it('does not search below two characters and reports API failures', async () => {
    vi.useFakeTimers();
    store.searchPatients(' A ');
    await vi.advanceTimersByTimeAsync(300);
    expect(api.patients).not.toHaveBeenCalled();
    expect(store.searchingPatients()).toBe(false);

    api.patients.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 500, statusText: 'boom' })),
    );
    store.searchPatients('Ana');
    await vi.advanceTimersByTimeAsync(250);
    expect(store.patientError()).not.toBe('');
    expect(store.searchingPatients()).toBe(false);
  });

  it('cancels a stale search when the query changes', async () => {
    const first = new Subject<Patient[]>();
    const second = new Subject<Patient[]>();
    api.patients.mockReturnValueOnce(first).mockReturnValueOnce(second);
    vi.useFakeTimers();
    store.searchPatients('Ana');
    await vi.advanceTimersByTimeAsync(250);
    store.searchPatients('Bruno');
    await vi.advanceTimersByTimeAsync(250);
    expect(first.observed).toBe(false);
    first.next([patient('p1')]);
    expect(store.patientResults()).toEqual([]);
    second.next([patient('p2', 'Bruno Costa')]);
    expect(store.patientResults()).toEqual([patient('p2', 'Bruno Costa')]);
  });

  it('routes a search result through the host only for a listed result', () => {
    const found = patient('p1');
    store.choosingPatient.set(true);
    store.patientResults.set([found]);
    store.chooseSearchResult(found);
    expect(choose).toHaveBeenCalledWith(found);

    choose.mockClear();
    store.choosingPatient.set(false);
    store.chooseSearchResult(found);
    expect(choose).not.toHaveBeenCalled();
    store.choosingPatient.set(true);
    store.chooseSearchResult(patient('other'));
    expect(choose).not.toHaveBeenCalled();
  });

  it('prefills the new patient form only from a lettered query', () => {
    store.patientQuery.set('Ana');
    store.startNewPatient();
    expect(store.newPatient()).toEqual({ name: 'Ana', phone: '', taxNumber: '' });
    expect(store.creatingPatient()).toBe(true);

    store.patientQuery.set('123');
    store.startNewPatient();
    expect(store.newPatient().name).toBe('');
    store.backToPatientSearch();
    expect(store.creatingPatient()).toBe(false);
  });

  it('creates a patient through the host once, clearing busy afterwards', async () => {
    const created = patient('new');
    api.createPatient.mockReturnValue(of(created));
    store.newPatient.set({ name: '  Ana Nova  ', phone: '', taxNumber: '  ' });
    await store.createPatient();
    expect(api.createPatient).toHaveBeenCalledWith({
      name: 'Ana Nova',
      email: null,
      phone: null,
      taxNumber: null,
      birthDate: null,
    });
    expect(choose).toHaveBeenCalledWith(created);
    expect(busy()).toBe(false);
    expect(store.patientError()).toBe('');
  });

  it('blocks creation while busy, without a name or after a failure', async () => {
    busy.set(true);
    store.newPatient.set({ name: 'Ana', phone: '', taxNumber: '' });
    await store.createPatient();
    expect(api.createPatient).not.toHaveBeenCalled();
    busy.set(false);

    store.newPatient.set({ name: '   ', phone: '', taxNumber: '' });
    await store.createPatient();
    expect(api.createPatient).not.toHaveBeenCalled();

    api.createPatient.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 500, statusText: 'boom' })),
    );
    store.newPatient.set({ name: 'Ana', phone: '', taxNumber: '' });
    await store.createPatient();
    expect(store.patientError()).not.toBe('');
    expect(choose).not.toHaveBeenCalled();
    expect(busy()).toBe(false);
  });

  it('opens the dialog only when not frozen or busy and guards closing on drafts', () => {
    frozen.set(true);
    store.openPatientDialog();
    expect(store.choosingPatient()).toBe(false);
    frozen.set(false);
    busy.set(true);
    store.openPatientDialog();
    expect(store.choosingPatient()).toBe(false);
    busy.set(false);
    store.openPatientDialog();
    expect(store.choosingPatient()).toBe(true);

    store.newPatient.set({ name: 'Rascunho', phone: '', taxNumber: '' });
    store.creatingPatient.set(true);
    expect(store.hasPatientDialogDraft()).toBe(true);
    store.requestClosePatientDialog();
    expect(store.confirmPatientDiscard()).toBe(true);
    expect(store.choosingPatient()).toBe(true);

    store.discardPatientDialog();
    expect(store.confirmPatientDiscard()).toBe(false);
    expect(store.choosingPatient()).toBe(false);
    expect(store.creatingPatient()).toBe(false);
  });

  it('select applies the patient and resets the dialog state', () => {
    const found = patient('p1');
    store.choosingPatient.set(true);
    store.creatingPatient.set(true);
    store.confirmPatientDiscard.set(true);
    store.select(found);
    expect(store.patient()).toEqual(found);
    expect(store.choosingPatient()).toBe(false);
    expect(store.creatingPatient()).toBe(false);
    expect(store.confirmPatientDiscard()).toBe(false);
  });
});
