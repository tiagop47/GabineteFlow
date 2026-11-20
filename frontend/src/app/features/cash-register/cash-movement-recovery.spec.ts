import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ClinicApi } from '../../core/clinic-api';
import { CashMovementAttempt, CashMovementRecoveryStore } from './cash-movement-recovery';

describe('CashMovementRecoveryStore & Idempotency-Key headers', () => {
  let store: CashMovementRecoveryStore;

  const attempt: CashMovementAttempt = {
    key: 'idem-cash-1',
    body: {
      type: 'Income',
      amount: 25.5,
      method: 'Cash',
      description: 'Venda avulso',
    },
  };

  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    store = TestBed.inject(CashMovementRecoveryStore);
  });

  afterEach(() => sessionStorage.clear());

  it('persiste, lê, limpa pela chave exata e descarta por utilizador e gabinete', () => {
    store.save('user-a', 'clinic-1', attempt);
    expect(store.read('user-a', 'clinic-1')).toEqual(attempt);
    expect(store.read('user-b', 'clinic-1')).toBeNull();

    store.clear('user-a', 'clinic-1', 'other-key');
    expect(store.read('user-a', 'clinic-1')).toEqual(attempt);

    store.clear('user-a', 'clinic-1', 'idem-cash-1');
    expect(store.read('user-a', 'clinic-1')).toBeNull();

    store.save('user-a', 'clinic-1', attempt);
    store.discard('user-a', 'clinic-1');
    expect(store.read('user-a', 'clinic-1')).toBeNull();
  });

  it('recusa entradas corrompidas para falhar fechado', () => {
    sessionStorage.setItem('gabineteflow.cash-movement-recovery.v1:user-a:clinic-1', '{invalido');
    expect(() => store.read('user-a', 'clinic-1')).toThrow();
  });

  it('envia o cabeçalho Idempotency-Key em movimentos de caixa e registos clínicos', () => {
    const api = TestBed.inject(ClinicApi);
    const http = TestBed.inject(HttpTestingController);

    api.addCashMovement(attempt.body, 'cash-key-123').subscribe();
    const cashReq = http.expectOne('/api/cash-register/movements');
    expect(cashReq.request.headers.get('Idempotency-Key')).toBe('cash-key-123');
    cashReq.flush({});

    api
      .addClinicalRecord(
        'patient-1',
        {
          practitionerId: 'p1',
          type: 'Consultation',
          title: 'Consulta',
          notes: 'Notas',
          diagnosis: null,
          prescription: null,
          isConfidential: false,
        },
        'clinical-key-456',
      )
      .subscribe();
    const clinicalReq = http.expectOne('/api/patients/patient-1/clinical-records');
    expect(clinicalReq.request.headers.get('Idempotency-Key')).toBe('clinical-key-456');
    clinicalReq.flush({});

    http.verify();
  });
});
