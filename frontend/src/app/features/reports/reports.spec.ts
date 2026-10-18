import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { Reports } from './reports';

describe('Operador na conferência de caixa', () => {
  const operatorId = '180e7555-f7a9-4d9b-b908-5590dfb51029';
  const api = { blindCashClose: vi.fn() };
  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [Reports],
      providers: [{ provide: ClinicApi, useValue: api }],
    });
    TestBed.inject(Session).user.set({
      id: operatorId,
      name: 'Ana Silva',
      roles: ['Admin'],
      clinicId: 'c',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
      activeModules: ['Core', 'Reports'],
    });
  });

  it('apresenta o nome no resultado e na assinatura impressa em vez do GUID', async () => {
    api.blindCashClose.mockReturnValue(
      of({
        date: '2026-10-18',
        closedBy: operatorId,
        closedAt: '2026-10-18T01:52:00Z',
        countedCash: 0,
        countedCard: 0,
        countedMbWay: 0,
        totalCounted: 0,
        expectedCash: 0,
        expectedCard: 0,
        expectedMbWay: 0,
        expectedTotal: 0,
        cashDifference: 0,
        totalDifference: 0,
        status: 'Exato',
        reconciliation: { xdTotal: 0, xdConnected: false, xdTotalsByMethod: [], discrepancies: [] },
      }),
    );
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('.diff-banner')?.textContent).toContain('Ana Silva');
    expect(page.querySelector('.signature-row')?.textContent).toContain('Ana Silva');
    expect(page.textContent).not.toContain(operatorId);
  });

  it('mostra o erro de acesso na carga inicial em vez de o ocultar', async () => {
    api.blindCashClose.mockReturnValue(
      throwError(
        () =>
          new HttpErrorResponse({
            status: 403,
            error: { code: 'EstablishmentAccessDenied' },
          }),
      ),
    );
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Já não tem acesso a este estabelecimento');
    expect(TestBed.inject(Session).user()?.name).toBe('Ana Silva');
  });
});
