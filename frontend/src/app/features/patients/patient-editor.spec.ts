import { TestBed } from '@angular/core/testing';
import { of, Subject, type Observable } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Patient } from '../../core/models';
import { PatientEditor } from './patient-editor';

const originalShowModal = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'showModal');
beforeEach(() =>
  Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
    configurable: true,
    value: vi.fn(),
  }),
);
afterEach(() => {
  if (originalShowModal)
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', originalShowModal);
  else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
});

const record: Patient = {
  id: 'patient',
  name: 'Paciente teste',
  phone: '+351912000701',
  email: null,
  taxNumber: null,
  active: true,
  version: 1,
};

async function setup(patient: Patient | null = null) {
  const api = {
    patient: vi.fn<(id: string) => Observable<Patient>>().mockReturnValue(of(patient!)),
    createPatient: vi.fn<(value: unknown) => Observable<Patient>>().mockReturnValue(of(record)),
    updatePatient: vi
      .fn<(patient: Patient, value: Record<string, unknown>) => Observable<Patient>>()
      .mockReturnValue(of(record)),
  };
  TestBed.configureTestingModule({
    imports: [PatientEditor],
    providers: [{ provide: ClinicApi, useValue: api }],
  });
  const fixture = TestBed.createComponent(PatientEditor);
  fixture.componentRef.setInput('patient', patient);
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
  return { fixture, api, component: fixture.componentInstance };
}

describe('Data de nascimento na ficha', () => {
  it('permite criar um paciente sem XD com data opcional', async () => {
    const { component, api } = await setup();
    component['form'].patchValue({ name: 'Paciente teste', birthDate: '2000-02-29' });
    await component.submit();
    expect(api.createPatient).toHaveBeenCalledWith(
      expect.objectContaining({ birthDate: '2000-02-29' }),
    );
  });

  it('mostra a data XD só de leitura e não a envia numa alteração dos contactos', async () => {
    const { component, api, fixture } = await setup({
      ...record,
      birthDate: '1990-08-15',
      birthDateReadOnly: true,
    });
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('Data fornecida pelo XD');
    expect(component['form'].controls.birthDate.disabled).toBe(true);
    await component.submit();
    expect(api.updatePatient).toHaveBeenCalled();
    expect(api.updatePatient.mock.calls[0][1]).not.toHaveProperty('birthDate');
  });

  it('permite retirar a data local enviando null explicitamente', async () => {
    const { component, api } = await setup({
      ...record,
      birthDate: '1990-08-15',
      birthDateReadOnly: false,
    });
    component['form'].controls.birthDate.setValue('');
    await component.submit();
    expect(api.updatePatient.mock.calls[0][1]).toHaveProperty('birthDate', null);
  });

  it('bloqueia a gravação enquanto carrega a ficha atual e usa a versão mais recente', async () => {
    const pending = new Subject<Patient>();
    const api = {
      patient: vi.fn<(id: string) => Observable<Patient>>().mockReturnValue(pending.asObservable()),
      createPatient: vi.fn<(value: unknown) => Observable<Patient>>().mockReturnValue(of(record)),
      updatePatient: vi
        .fn<(patient: Patient, value: Record<string, unknown>) => Observable<Patient>>()
        .mockReturnValue(of({ ...record, version: 6 })),
    };
    TestBed.configureTestingModule({
      imports: [PatientEditor],
      providers: [{ provide: ClinicApi, useValue: api }],
    });
    const fixture = TestBed.createComponent(PatientEditor);
    fixture.componentRef.setInput('patient', { ...record, version: 1 });
    fixture.detectChanges();

    await fixture.componentInstance.submit();
    expect(api.updatePatient).not.toHaveBeenCalled();

    pending.next({ ...record, version: 5, birthDate: '1991-03-04', birthDateReadOnly: false });
    pending.complete();
    await fixture.whenStable();
    fixture.detectChanges();

    await fixture.componentInstance.submit();
    expect(api.updatePatient).toHaveBeenCalledOnce();
    expect(api.updatePatient.mock.calls[0][0].version).toBe(5);
  });
});
