import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { of, Subject, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { Reports } from './reports';

describe('Datas dos relatórios no fuso do gabinete', () => {
  const api = { cashClosure: vi.fn(), activityReport: vi.fn() };

  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'] });
    api.cashClosure.mockReset().mockReturnValue(of(null));
    api.activityReport.mockReset().mockReturnValue(of(null));
    TestBed.configureTestingModule({
      imports: [Reports],
      providers: [{ provide: ClinicApi, useValue: api }],
    });
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  describe.each([
    {
      zone: 'Europe/Lisbon',
      instant: '2026-06-30T23:30:00Z',
      date: '2026-07-01',
      monday: '2026-06-29',
      month: '2026-07-01',
      dayStart: '2026-06-30T23:00:00Z',
      weekStart: '2026-06-28T23:00:00Z',
      monthStart: '2026-06-30T23:00:00Z',
      end: '2026-07-01T23:00:00Z',
    },
    {
      zone: 'Europe/Lisbon',
      instant: '2026-07-05T23:30:00Z',
      date: '2026-07-06',
      monday: '2026-07-06',
      month: '2026-07-01',
      dayStart: '2026-07-05T23:00:00Z',
      weekStart: '2026-07-05T23:00:00Z',
      monthStart: '2026-06-30T23:00:00Z',
      end: '2026-07-06T23:00:00Z',
    },
    {
      zone: 'Atlantic/Azores',
      instant: '2026-11-01T00:30:00Z',
      date: '2026-10-31',
      monday: '2026-10-26',
      month: '2026-10-01',
      dayStart: '2026-10-31T01:00:00Z',
      weekStart: '2026-10-26T01:00:00Z',
      monthStart: '2026-10-01T00:00:00Z',
      end: '2026-11-01T01:00:00Z',
    },
    {
      zone: 'Atlantic/Azores',
      instant: '2026-11-02T00:30:00Z',
      date: '2026-11-01',
      monday: '2026-10-26',
      month: '2026-11-01',
      dayStart: '2026-11-01T01:00:00Z',
      weekStart: '2026-10-26T01:00:00Z',
      monthStart: '2026-11-01T01:00:00Z',
      end: '2026-11-02T01:00:00Z',
    },
  ])('$zone em $instant', (scenario) => {
    beforeEach(() => {
      vi.setSystemTime(new Date(scenario.instant));
      TestBed.inject(Session).user.set({
        id: 'operator',
        name: 'Operador',
        roles: ['Admin'],
        clinicId: 'clinic',
        clinicName: 'Gabinete',
        timeZone: scenario.zone,
        activeModules: ['Core', 'Reports'],
      });
    });

    it('inicia a caixa e a atividade com datas civis do gabinete', () => {
      const reports = TestBed.createComponent(Reports).componentInstance;
      expect(reports['cashDate']()).toBe(scenario.date);
      expect(reports['actFrom']()).toBe(scenario.month);
      expect(reports['actTo']()).toBe(scenario.date);
      expect(api.cashClosure).toHaveBeenCalledExactlyOnceWith(scenario.date);
    });

    it.each([
      ['setRangeToday', 'date', 'dayStart'],
      ['setRangeThisWeek', 'monday', 'weekStart'],
      ['setRangeThisMonth', 'month', 'monthStart'],
    ] as const)(
      '%s usa limites civis sem deslocar o início em UTC',
      async (method, from, start) => {
        const fixture = TestBed.createComponent(Reports);
        const reports = fixture.componentInstance;
        reports[method]();
        await fixture.whenStable();
        expect(reports['actFrom']()).toBe(scenario[from]);
        expect(reports['actTo']()).toBe(scenario.date);
        expect(api.activityReport).toHaveBeenCalledExactlyOnceWith(scenario[start], scenario.end);
      },
    );

    it('formata a hora de impressão em pt-PT com fuso explícito', () => {
      const expected = new Date(scenario.instant).toLocaleString('pt-PT', {
        timeZone: scenario.zone,
      });
      const format = vi.spyOn(Date.prototype, 'toLocaleString');
      const reports = TestBed.createComponent(Reports).componentInstance;
      expect(reports.nowFormatted()).toBe(expected);
      expect(format).toHaveBeenCalledWith('pt-PT', { timeZone: scenario.zone });
    });
  });
});

describe('Operador na conferência de caixa', () => {
  const operatorId = '180e7555-f7a9-4d9b-b908-5590dfb51029';
  const api = { blindCashClose: vi.fn(), cashClosure: vi.fn(), reopenCashClosure: vi.fn() };
  beforeEach(() => {
    api.blindCashClose.mockReset();
    api.reopenCashClosure.mockReset();
    api.cashClosure.mockReset();
    api.cashClosure.mockReturnValue(of(null));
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

  const saved = {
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
  };

  it('um dia já fechado mostra o fecho guardado, sem formulário, e só reabre com motivo', async () => {
    api.cashClosure.mockReturnValue(of(saved));
    api.reopenCashClosure.mockReturnValue(of(undefined));
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('form')!.hidden).toBe(true);
    expect(page.querySelector('.diff-banner')).not.toBeNull();
    const reopen = () =>
      Array.from(page.querySelectorAll('button')).find((b) =>
        b.textContent?.includes('Reabrir fecho'),
      )!;
    expect(reopen().disabled).toBe(true);

    const reason = page.querySelector('input[maxlength="500"]') as HTMLInputElement;
    reason.value = 'Contagem errada';
    reason.dispatchEvent(new Event('input'));
    await fixture.componentInstance.reopenCashClose();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.reopenCashClosure).toHaveBeenCalledWith(expect.any(String), 'Contagem errada');
    expect(page.querySelector('form')!.hidden).toBe(false);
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
    await fixture.componentInstance.submitBlindClose();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('.diff-banner')?.textContent).toContain('Ana Silva');
    expect(page.querySelector('.signature-row')?.textContent).toContain('Ana Silva');
    expect(page.textContent).not.toContain(operatorId);
  });

  it('mostra o erro de acesso ao submeter a contagem', async () => {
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
    await fixture.componentInstance.submitBlindClose();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Já não tem acesso a este estabelecimento');
    expect(TestBed.inject(Session).user()?.name).toBe('Ana Silva');
  });

  it.each([
    ['Quebra', -100, 'faltam'],
    ['Divergente', 0, 'meios de pagamento diferentes'],
  ])('mostra %s sem confirmar a contagem como certa', async (status, totalDifference, message) => {
    api.blindCashClose.mockReturnValue(
      of({
        date: '2026-10-20',
        closedBy: operatorId,
        closedAt: '2026-10-20T12:00:00Z',
        countedCash: 0,
        countedCard: 0,
        countedMbWay: 0,
        totalCounted: 0,
        expectedCash: 0,
        expectedCard: 100,
        expectedMbWay: 0,
        expectedTotal: 100,
        cashDifference: 0,
        totalDifference,
        status,
        reconciliation: { xdTotal: 0, xdConnected: false, xdTotalsByMethod: [], discrepancies: [] },
      }),
    );
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.componentInstance.submitBlindClose();
    await fixture.whenStable();
    fixture.detectChanges();
    const banner = fixture.nativeElement.querySelector('.diff-banner') as HTMLElement;
    expect(banner.textContent).toContain(message);
    expect(banner.classList.contains('exact')).toBe(false);
    expect(banner.classList.contains('shortage')).toBe(true);
  });

  const result = {
    date: '2026-10-20',
    closedBy: operatorId,
    closedAt: '2026-10-20T12:00:00Z',
    countedCash: 25,
    countedCard: 40,
    countedMbWay: 5,
    totalCounted: 70,
    expectedCash: 25,
    expectedCard: 40,
    expectedMbWay: 5,
    expectedTotal: 70,
    cashDifference: 0,
    totalDifference: 0,
    status: 'Exato',
    reconciliation: { xdTotal: 0, xdConnected: false, xdTotalsByMethod: [], discrepancies: [] },
  };

  function changeDate(page: HTMLElement, date: string): void {
    const input = page.querySelector('#cash-date-input') as HTMLInputElement;
    input.value = date;
    input.dispatchEvent(new Event('change'));
  }

  it('não confere nem mostra totais ou alarmes ao abrir ou mudar de data', async () => {
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    const page = fixture.nativeElement as HTMLElement;
    expect(api.blindCashClose).not.toHaveBeenCalled();
    expect(page.querySelector('.diff-banner')).toBeNull();
    expect(page.querySelector('.report-table')).toBeNull();
    expect(
      Array.from(page.querySelectorAll<HTMLButtonElement>('.cash-actions button')).every(
        (b) => b.disabled,
      ),
    ).toBe(true);
    changeDate(page, '2026-10-19');
    fixture.detectChanges();
    await fixture.whenStable();
    expect(api.blindCashClose).not.toHaveBeenCalled();
    expect(page.querySelector('.diff-banner')).toBeNull();
  });

  it('envia uma única conferência com os valores introduzidos ao submeter o formulário', async () => {
    api.blindCashClose.mockReturnValue(of(result));
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    changeDate(page, result.date);
    for (const [name, value] of Object.entries({
      countedCash: '25',
      countedCard: '40',
      countedMbWay: '5',
      notes: 'Contagem física',
    })) {
      const input = page.querySelector(`[formControlName="${name}"]`) as HTMLInputElement;
      input.value = value;
      input.dispatchEvent(new Event('input'));
    }
    page
      .querySelector('form')!
      .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.blindCashClose).toHaveBeenCalledExactlyOnceWith({
      date: result.date,
      countedCash: 25,
      countedCard: 40,
      countedMbWay: 5,
      notes: 'Contagem física',
    });
    expect(page.querySelector('.diff-banner')?.textContent).toContain('Contagens conferidas');
  });

  it('aceita totais eletrónicos negativos para reconciliar reembolsos', async () => {
    api.blindCashClose.mockReturnValue(of(result));
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    for (const [name, value] of Object.entries({ countedCard: '-40', countedMbWay: '-5' })) {
      const input = page.querySelector(`[formControlName="${name}"]`) as HTMLInputElement;
      input.value = value;
      input.dispatchEvent(new Event('input'));
    }
    await fixture.componentInstance.submitBlindClose();
    expect(api.blindCashClose).toHaveBeenCalledExactlyOnceWith(
      expect.objectContaining({ countedCash: 0, countedCard: -40, countedMbWay: -5 }),
    );
  });

  it.each([
    ['countedCash', '-1'],
    ['countedCard', '-1000000000'],
    ['countedMbWay', '-1000000000'],
    ['countedCard', '1000000000'],
    ['countedMbWay', '1000000000'],
  ])('recusa uma contagem fora dos limites em %s', async (name, value) => {
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    const input = fixture.nativeElement.querySelector(
      `[formControlName="${name}"]`,
    ) as HTMLInputElement;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await fixture.componentInstance.submitBlindClose();
    expect(api.blindCashClose).not.toHaveBeenCalled();
  });

  it('limpa o resultado, a impressão e a contagem anterior quando muda a data', async () => {
    api.blindCashClose.mockReturnValue(of(result));
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    changeDate(page, result.date);
    const cash = page.querySelector('[formControlName="countedCash"]') as HTMLInputElement;
    cash.value = '25';
    cash.dispatchEvent(new Event('input'));
    await fixture.componentInstance.submitBlindClose();
    fixture.detectChanges();
    expect(page.querySelector('.diff-banner')).not.toBeNull();
    fixture.componentInstance.openThermalClose();
    changeDate(page, '2026-10-21');
    fixture.detectChanges();
    expect(page.querySelector('.diff-banner')).toBeNull();
    expect(page.querySelector('.report-table')).toBeNull();
    expect(page.querySelector('gf-thermal-ticket')).toBeNull();
    expect(cash.value).toBe('0');
    expect(api.blindCashClose).toHaveBeenCalledTimes(1);
    expect(
      Array.from(page.querySelectorAll<HTMLButtonElement>('.cash-actions button')).every(
        (b) => b.disabled,
      ),
    ).toBe(true);
  });

  it.each(['success', 'error'])(
    'ignora uma resposta antiga (%s) sem afetar a nova conferência em curso',
    async (outcome) => {
      const old = new Subject<unknown>();
      const current = new Subject<unknown>();
      api.blindCashClose.mockReturnValueOnce(old).mockReturnValueOnce(current);
      const fixture = TestBed.createComponent(Reports);
      fixture.detectChanges();
      const page = fixture.nativeElement as HTMLElement;
      changeDate(page, result.date);
      const first = fixture.componentInstance.submitBlindClose();
      changeDate(page, '2026-10-21');
      // Returning to the original date must not revive its previous request.
      changeDate(page, result.date);
      const second = fixture.componentInstance.submitBlindClose();
      if (outcome === 'success') old.next({ ...result, status: 'Quebra', totalDifference: -100 });
      else old.error(new Error('Resposta antiga'));
      await first;
      fixture.detectChanges();
      expect(page.querySelector('.diff-banner')).toBeNull();
      expect(page.querySelector('[role="alert"]')).toBeNull();
      expect((page.querySelector('button[type="submit"]') as HTMLButtonElement).disabled).toBe(
        true,
      );
      current.next(result);
      await second;
      fixture.detectChanges();
      expect(page.querySelector('.diff-banner')?.textContent).toContain('Contagens conferidas');
      expect((page.querySelector('button[type="submit"]') as HTMLButtonElement).disabled).toBe(
        false,
      );
    },
  );

  it('retira o resultado anterior se uma nova conferência falhar', async () => {
    api.blindCashClose
      .mockReturnValueOnce(of(result))
      .mockReturnValueOnce(throwError(() => new Error('Falha de rede')));
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.componentInstance.submitBlindClose();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.diff-banner')).not.toBeNull();
    await fixture.componentInstance.submitBlindClose();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.diff-banner')).toBeNull();
    expect(fixture.nativeElement.querySelector('[role="alert"]')).not.toBeNull();
  });
});
