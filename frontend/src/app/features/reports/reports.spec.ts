import { LOCALE_ID } from '@angular/core';
import { registerLocaleData } from '@angular/common';
import localePt from '@angular/common/locales/pt-PT';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { firstValueFrom, of, Subject, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { ActivityReport, DailySummaryReport } from '../../core/models';
import { Reports } from './reports';
import { ReportsActivity } from './reports-activity';
import { buildDailySummaryCsv } from './reports-daily-summary';
import { ReloadProtection } from '../../core/app-update';
import { ToastService } from '../../shared/ui/toast';

registerLocaleData(localePt);

function button(page: HTMLElement, label: string): HTMLButtonElement {
  const match = Array.from(page.querySelectorAll('button')).find((b) =>
    b.textContent?.includes(label),
  );
  if (!match) throw new Error(`Botão em falta: ${label}`);
  return match;
}

function enterValue(input: HTMLInputElement, value: string, event = 'input'): void {
  input.value = value;
  input.dispatchEvent(new Event(event));
}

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

  it('protects a draft count even when it belongs to another day', () => {
    const fixture = TestBed.createComponent(Reports);
    const reports = fixture.componentInstance;
    const protection = TestBed.inject(ReloadProtection);
    expect(protection.blocked()).toBe(false);
    reports['blindForm'].markAsDirty();
    expect(protection.blocked()).toBe(true);
    reports['cashDrafts'].set('2026-11-20', reports['blindForm'].getRawValue());
    reports['blindForm'].markAsPristine();
    expect(protection.blocked()).toBe(true);
    reports['cashDrafts'].clear();
    expect(protection.blocked()).toBe(false);
    reports['busy'].set(true);
    expect(protection.blocked()).toBe(true);
    fixture.destroy();
    expect(protection.blocked()).toBe(false);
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
      const reportsFixture = TestBed.createComponent(Reports);
      reportsFixture.detectChanges();
      const reports = reportsFixture.componentInstance;
      const activity = TestBed.createComponent(ReportsActivity).componentInstance;
      expect(reports['cashDate']()).toBe(scenario.date);
      expect(activity['actFrom']()).toBe(scenario.month);
      expect(activity['actTo']()).toBe(scenario.date);
      expect(api.cashClosure).toHaveBeenCalledExactlyOnceWith(scenario.date);
    });

    it.each([
      ['setRangeToday', 'date', 'dayStart'],
      ['setRangeThisWeek', 'monday', 'weekStart'],
      ['setRangeThisMonth', 'month', 'monthStart'],
    ] as const)(
      '%s usa limites civis sem deslocar o início em UTC',
      async (method, from, start) => {
        const fixture = TestBed.createComponent(ReportsActivity);
        const activity = fixture.componentInstance;
        activity[method]();
        await fixture.whenStable();
        expect(activity['actFrom']()).toBe(scenario[from]);
        expect(activity['actTo']()).toBe(scenario.date);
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

  function enterCount(component: Reports): void {
    component['blindForm'].patchValue({ countedCash: 0, countedCard: 0, countedMbWay: 0 });
  }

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
    // Reopening is folded away so the saved result reads first.
    const reopenFold = page.querySelector<HTMLDetailsElement>(
      'details:has(input[maxlength="500"])',
    )!;
    expect(reopenFold.open).toBe(false);
    expect(reopenFold.querySelector('summary')?.textContent).toContain('Reabrir este fecho');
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
    await fixture.whenStable();
    enterCount(fixture.componentInstance);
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
    await fixture.whenStable();
    enterCount(fixture.componentInstance);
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
    await fixture.whenStable();
    enterCount(fixture.componentInstance);
    await fixture.componentInstance.submitBlindClose();
    await fixture.whenStable();
    fixture.detectChanges();
    const banner = fixture.nativeElement.querySelector('.diff-banner') as HTMLElement;
    expect(banner.textContent).toContain(message);
    expect(banner.classList.contains('exact')).toBe(false);
    expect(banner.classList.contains('shortage')).toBe(true);
  });

  it('mostra Sobra com sinal positivo e sem classes de exato ou quebra', async () => {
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
        expectedCard: 0,
        expectedMbWay: 0,
        expectedTotal: 0,
        cashDifference: 0,
        totalDifference: 25,
        status: 'Sobra',
        reconciliation: { xdTotal: 0, xdConnected: false, xdTotalsByMethod: [], discrepancies: [] },
      }),
    );
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    enterCount(fixture.componentInstance);
    await fixture.componentInstance.submitBlindClose();
    await fixture.whenStable();
    fixture.detectChanges();
    const banner = fixture.nativeElement.querySelector('.diff-banner') as HTMLElement;
    expect(banner.textContent).toContain('sobram');
    expect(banner.classList.contains('overage')).toBe(true);
    expect(banner.classList.contains('exact')).toBe(false);
    expect(banner.classList.contains('shortage')).toBe(false);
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
    enterValue(input, date, 'change');
  }

  it('não fecha um dia futuro, mas continua a permitir consultá-lo', async () => {
    api.blindCashClose.mockReturnValue(of(saved));
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    const page = fixture.nativeElement as HTMLElement;
    changeDate(page, '2099-01-01');
    await fixture.whenStable();
    for (const input of Array.from(
      page.querySelectorAll<HTMLInputElement>('input[type="number"]'),
    )) {
      enterValue(input, '0');
    }
    fixture.detectChanges();

    expect(api.cashClosure).toHaveBeenLastCalledWith('2099-01-01');
    expect(page.querySelector('#cash-close-warning')!.textContent).toContain('dia futuro');
    expect(page.querySelector<HTMLButtonElement>('button[type="submit"]')!.disabled).toBe(true);
    await fixture.componentInstance.submitBlindClose();
    expect(api.blindCashClose).not.toHaveBeenCalled();
  });

  it('só envia zeros depois de os introduzir nos três campos', async () => {
    api.blindCashClose.mockReturnValue(of(saved));
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const fields = Array.from(page.querySelectorAll<HTMLInputElement>('input[type="number"]'));
    const submit = page.querySelector<HTMLButtonElement>('button[type="submit"]')!;

    expect(fields.map((input) => input.value)).toEqual(['', '', '']);
    expect(submit.disabled).toBe(false);
    submit.click();
    fixture.detectChanges();
    expect(fields.map((field) => field.getAttribute('aria-invalid'))).toEqual([
      'true',
      'true',
      'true',
    ]);
    expect(api.blindCashClose).not.toHaveBeenCalled();

    for (const input of fields) {
      input.value = '0';
      input.dispatchEvent(new Event('input'));
    }
    fixture.detectChanges();
    expect(submit.disabled).toBe(false);
    submit.click();
    await fixture.whenStable();
    expect(api.blindCashClose).toHaveBeenCalledExactlyOnceWith(
      expect.objectContaining({ countedCash: 0, countedCard: 0, countedMbWay: 0 }),
    );
  });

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
    await fixture.whenStable();
    fixture.detectChanges();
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
    fixture.detectChanges();
    button(page, 'Conferir e gerar relatório de fecho').click();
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
    await fixture.whenStable();
    const page = fixture.nativeElement as HTMLElement;
    for (const [name, value] of Object.entries({
      countedCash: '0',
      countedCard: '-40',
      countedMbWay: '-5',
    })) {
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
    ['countedCash', '1000000000'],
    ['countedCard', '-1000000000'],
    ['countedMbWay', '-1000000000'],
    ['countedCard', '1000000000'],
    ['countedMbWay', '1000000000'],
  ])('recusa uma contagem fora dos limites em %s', async (name, value) => {
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    enterCount(fixture.componentInstance);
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
    await fixture.whenStable();
    enterCount(fixture.componentInstance);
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
    expect(cash.value).toBe('');
    expect(api.blindCashClose).toHaveBeenCalledTimes(1);
    expect(
      Array.from(page.querySelectorAll<HTMLButtonElement>('.cash-actions button')).every(
        (b) => b.disabled,
      ),
    ).toBe(true);
  });

  it.each(['success', 'error'])(
    'ignora uma leitura antiga (%s) sem afetar a leitura mais recente da mesma data',
    async (outcome) => {
      const old = new Subject<unknown>();
      const current = new Subject<unknown>();
      api.cashClosure
        .mockReturnValueOnce(old)
        .mockReturnValueOnce(of(null))
        .mockReturnValueOnce(current);
      const fixture = TestBed.createComponent(Reports);
      fixture.detectChanges();
      const page = fixture.nativeElement as HTMLElement;
      const date = page.querySelector<HTMLInputElement>('#cash-date-input')!.value;
      changeDate(page, '2026-10-21');
      // Returning to the original date must not revive its previous request.
      changeDate(page, date);
      if (outcome === 'success') old.next({ ...result, status: 'Quebra', totalDifference: -100 });
      else old.error(new Error('Resposta antiga'));
      await fixture.whenStable();
      fixture.detectChanges();
      expect(page.querySelector('.diff-banner')).toBeNull();
      expect(page.querySelector('[role="alert"]')).toBeNull();
      expect(page.querySelector('form')?.hidden).toBe(true);
      current.next(result);
      await fixture.whenStable();
      fixture.detectChanges();
      expect(page.querySelector('.diff-banner')?.textContent).toContain('Contagens conferidas');
      expect(page.querySelector('form')?.hidden).toBe(true);
    },
  );

  it('recusa nova submissão direta após o fecho confirmado', async () => {
    api.blindCashClose.mockReturnValue(of(result));
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    enterCount(fixture.componentInstance);
    await fixture.componentInstance.submitBlindClose();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.diff-banner')).not.toBeNull();
    await fixture.componentInstance.submitBlindClose();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.diff-banner')).not.toBeNull();
    expect(api.blindCashClose).toHaveBeenCalledTimes(1);
  });

  it('mostra o rótulo "Data da caixa:" e inclui data-label em todas as células da linha Total geral', async () => {
    api.cashClosure.mockReturnValue(of(result));
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('label[for="cash-date-input"]')?.textContent?.trim()).toBe(
      'Data da caixa:',
    );

    const totalCells = Array.from(
      page.querySelectorAll<HTMLTableCellElement>('.report-table.table-cards tr.total-row td'),
    );
    expect(totalCells.length).toBe(5);
    expect(totalCells[0].getAttribute('data-label')).toBeNull();
    expect(totalCells.slice(1).map((cell) => cell.getAttribute('data-label'))).toEqual([
      'Contagem física',
      'GabineteFlow (esperado)',
      'XD faturação (emitido)',
      'Diferença de caixa',
    ]);
  });
});

describe('Período dos resultados de atividade', () => {
  it('mostra e imprime o período mais recente mesmo quando outra resposta chega depois', async () => {
    const old = new Subject<ActivityReport>();
    const current = new Subject<ActivityReport>();
    const activityReport = vi.fn().mockReturnValueOnce(old).mockReturnValueOnce(current);
    TestBed.configureTestingModule({
      imports: [Reports],
      providers: [
        { provide: ClinicApi, useValue: { cashClosure: () => of(null), activityReport } },
      ],
    });
    TestBed.inject(Session).user.set({
      id: 'operator',
      name: 'Operador',
      roles: ['Admin'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
      activeModules: ['Reports'],
    });

    const fixture = TestBed.createComponent(Reports);
    const component = fixture.componentInstance;
    component['activeTab'].set('activity');
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const [fromInput, toInput] = Array.from(
      page.querySelectorAll<HTMLInputElement>('input[type="date"]'),
    );
    enterValue(fromInput, '2026-11-17', 'change');
    enterValue(toInput, '2026-11-17', 'change');
    fixture.detectChanges();
    button(page, 'Atualizar relatório').click();
    const report: ActivityReport = {
      from: '2026-11-17T00:00:00Z',
      to: '2026-11-18T00:00:00Z',
      totalAppointments: 1,
      completedAppointments: 0,
      cancelledAppointments: 0,
      noShowAppointments: 0,
      totalExpectedRevenue: 0,
      totalCompletedRevenue: 0,
      attendanceRatePercent: 0,
      byPractitioner: [],
      byService: [],
    };
    current.next(report);
    await fixture.whenStable();
    old.next({ ...report, from: '2026-11-16T00:00:00Z', totalAppointments: 7 });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.querySelector('.kpi-value')?.textContent).toBe('1');
    expect(page.querySelector('[class~="print:block!"]')?.textContent).toContain(
      '2026-11-17 a 2026-11-17',
    );
    const from = page.querySelector<HTMLInputElement>('input[type="date"]')!;
    from.value = '2026-11-16';
    from.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(page.querySelector('.kpi-value')).toBeNull();
    expect(page.querySelector<HTMLButtonElement>('.cash-actions button')?.disabled).toBe(true);
    expect(activityReport).toHaveBeenCalledTimes(2);
  });
});

describe('Estados de leitura dos relatórios', () => {
  const api = {
    cashClosure: vi.fn(),
    blindCashClose: vi.fn(),
    reopenCashClosure: vi.fn(),
    activityReport: vi.fn(),
    dailySummary: vi.fn(),
  };

  const savedClose = {
    date: '2026-10-18',
    closedBy: 'operator',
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

  const report = (totalAppointments: number): ActivityReport => ({
    from: '2026-11-01T00:00:00Z',
    to: '2026-11-03T00:00:00Z',
    totalAppointments,
    completedAppointments: 0,
    cancelledAppointments: 0,
    noShowAppointments: 0,
    totalExpectedRevenue: 0,
    totalCompletedRevenue: 0,
    attendanceRatePercent: 0,
    byPractitioner: [],
    byService: [],
  });

  beforeEach(() => {
    api.cashClosure.mockReset().mockReturnValue(of(null));
    api.blindCashClose.mockReset();
    api.reopenCashClosure.mockReset();
    api.activityReport.mockReset().mockReturnValue(of(null));
    api.dailySummary.mockReset().mockReturnValue(of(null));
    TestBed.configureTestingModule({
      imports: [Reports],
      providers: [{ provide: ClinicApi, useValue: api }],
    });
    TestBed.inject(Session).user.set({
      id: 'operator',
      name: 'Operador',
      roles: ['Admin'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
      activeModules: ['Core', 'Reports'],
    });
  });

  it('pede confirmação para sair com uma contagem de outro dia e conserva o rascunho', async () => {
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const date = page.querySelector<HTMLInputElement>('input[type="date"]')!;
    const originalDate = date.value;
    const cash = page.querySelector<HTMLInputElement>('[formcontrolname="countedCash"]')!;
    enterValue(cash, '12.50');
    enterValue(date, '2026-10-18', 'change');
    await fixture.whenStable();
    fixture.detectChanges();
    expect(cash.value).toBe('');
    expect(fixture.componentInstance.hasUnsavedChanges()).toBe(true);

    const keep = firstValueFrom(fixture.componentInstance.requestLeaveConfirmation());
    fixture.detectChanges();
    expect(page.querySelector('dialog')?.textContent).toContain(
      'Descartar alterações do fecho de caixa',
    );
    button(page, 'Continuar nos relatórios').click();
    expect(await keep).toBe(false);
    enterValue(date, originalDate, 'change');
    await fixture.whenStable();
    fixture.detectChanges();
    expect(cash.value).toBe('12.5');

    const discard = firstValueFrom(fixture.componentInstance.requestLeaveConfirmation());
    fixture.detectChanges();
    button(page, 'Descartar e sair').click();
    expect(await discard).toBe(true);
  });

  it('mostra erros nos três valores em falta ao tentar fechar a caixa', async () => {
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const submit = button(page, 'Conferir e gerar relatório de fecho');
    expect(submit.disabled).toBe(false);
    submit.click();
    fixture.detectChanges();
    const fields = Array.from(page.querySelectorAll<HTMLInputElement>('form input[type="number"]'));
    expect(fields).toHaveLength(3);
    for (const field of fields) {
      expect(field.getAttribute('aria-invalid')).toBe('true');
      expect(
        page.querySelector('#' + field.getAttribute('aria-describedby'))?.textContent,
      ).toContain('Indique');
    }
    expect(api.blindCashClose).not.toHaveBeenCalled();
  });

  it('conserva o formulário e os valores quando o fecho é recusado com 400', async () => {
    api.blindCashClose.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 400 })));
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const fields = Array.from(page.querySelectorAll<HTMLInputElement>('form input[type="number"]'));
    fields.forEach((field) => enterValue(field, '12.50'));
    fixture.detectChanges();
    button(page, 'Conferir e gerar relatório de fecho').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.querySelector('form')?.hidden).toBe(false);
    expect(fields.map((field) => field.value)).toEqual(['12.50', '12.50', '12.50']);
    expect(page.querySelector('[role="alert"]')?.textContent).toContain('Verifique os dados');
    expect(page.textContent).not.toContain('Consulte o fecho guardado para confirmar');
  });

  it('mostra a data e hora do fecho no fuso do gabinete mesmo quando muda o dia UTC', async () => {
    TestBed.inject(Session).user.update((user) => ({ ...user!, timeZone: 'Atlantic/Azores' }));
    api.cashClosure.mockReturnValue(of({ ...savedClose, closedAt: '2026-11-18T00:52:00Z' }));
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('17/11/2026 23:52');
  });

  it('abre o teclado decimal nos três campos da contagem', async () => {
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(
      Array.from(page.querySelectorAll<HTMLInputElement>('form input[type="number"]')).map(
        (input) => input.inputMode,
      ),
    ).toEqual(['decimal', 'decimal', 'decimal']);
  });

  it('só mostra o formulário de fecho depois de a API confirmar a ausência de fecho', async () => {
    const pending = new Subject<unknown>();
    api.cashClosure.mockReturnValue(pending);
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const form = page.querySelector('form') as HTMLFormElement;

    expect(form.hidden).toBe(true);
    expect(page.querySelector('gf-skeleton')).not.toBeNull();
    const status = page.querySelector('[role="status"]')!;
    expect(status.textContent).toContain('A consultar o fecho guardado');
    expect(status.closest('[aria-busy="true"]')).toBeNull();
    fixture.componentInstance['blindForm'].patchValue({
      countedCash: 0,
      countedCard: 0,
      countedMbWay: 0,
    });
    await fixture.componentInstance.submitBlindClose();
    expect(api.blindCashClose).not.toHaveBeenCalled();

    pending.next(null);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(form.hidden).toBe(false);
    expect(page.querySelector('gf-skeleton')).toBeNull();
  });

  it('mostra o resultado guardado sem formulário quando o dia já tem fecho', async () => {
    api.cashClosure.mockReturnValue(of(savedClose));
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    expect(page.querySelector('form')!.hidden).toBe(true);
    expect(page.querySelector('.diff-banner')).not.toBeNull();
    expect(page.querySelector('gf-skeleton')).toBeNull();
  });

  it('mostra uma observação longa na região que permite a sua quebra', async () => {
    const notes = 'R'.repeat(1000);
    api.cashClosure.mockReturnValue(of({ ...savedClose, notes }));
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('.diff-banner > .min-w-0.wrap-anywhere')?.textContent).toContain(
      notes,
    );
    expect(button(page, 'Talão térmico').disabled).toBe(false);
    expect(button(page, 'Imprimir relatório de fecho').disabled).toBe(false);
  });

  it('guarda contagens e observações independentes ao trocar a data do caixa', async () => {
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const date = page.querySelector<HTMLInputElement>('#cash-date-input')!;
    const start = date.value;
    const other = start === '2026-10-19' ? '2026-10-20' : '2026-10-19';
    const cash = page.querySelector<HTMLInputElement>('[formControlName="countedCash"]')!;
    const notes = page.querySelector<HTMLInputElement>('[formControlName="notes"]')!;
    enterValue(cash, '42');
    enterValue(notes, 'Contagem da primeira data');

    enterValue(date, other, 'change');
    await fixture.whenStable();
    fixture.detectChanges();
    expect(cash.value).toBe('');
    expect(notes.value).toBe('');
    enterValue(cash, '3');

    enterValue(date, start, 'change');
    await fixture.whenStable();
    fixture.detectChanges();
    expect(cash.value).toBe('42');
    expect(notes.value).toBe('Contagem da primeira data');

    enterValue(date, other, 'change');
    await fixture.whenStable();
    fixture.detectChanges();
    expect(cash.value).toBe('3');
    expect(notes.value).toBe('');
    expect(api.blindCashClose).not.toHaveBeenCalled();
  });

  it('protege a reabertura e as duas impressões durante a recuperação após falha', async () => {
    const verify = new Subject<unknown>();
    const reopen = new Subject<unknown>();
    api.cashClosure.mockReturnValueOnce(of(savedClose)).mockReturnValueOnce(verify);
    api.reopenCashClosure.mockReturnValue(reopen);
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const print = vi.spyOn(window, 'print').mockImplementation(() => undefined);
    try {
      enterValue(page.querySelector('input[maxlength="500"]')!, 'Reconferir caixa');
      fixture.detectChanges();
      expect(fixture.componentInstance.hasUnsavedChanges()).toBe(true);
      const show = vi.spyOn(TestBed.inject(ToastService), 'show');
      button(page, 'Reabrir fecho').click();
      expect(await firstValueFrom(fixture.componentInstance.requestLeaveConfirmation())).toBe(
        false,
      );
      expect(show).toHaveBeenCalledWith('Aguarde o fim da gravação', { duration: 4000 });
      reopen.error(new HttpErrorResponse({ status: 0 }));
      await fixture.whenStable();
      fixture.detectChanges();
      expect(page.querySelector('gf-alert')?.textContent).toContain('Consulte o fecho guardado');

      button(page, 'Tentar novamente').click();
      fixture.detectChanges();
      expect(page.querySelector('gf-skeleton')).not.toBeNull();
      expect(button(page, 'Talão térmico').disabled).toBe(true);
      expect(button(page, 'Imprimir relatório de fecho').disabled).toBe(true);
      await fixture.componentInstance.reopenCashClose();
      fixture.componentInstance.printA4();
      fixture.componentInstance.openThermalClose();
      expect(api.reopenCashClosure).toHaveBeenCalledTimes(1);
      expect(print).not.toHaveBeenCalled();
      expect(page.querySelector('gf-thermal-ticket')).toBeNull();

      verify.next(savedClose);
      await fixture.whenStable();
      fixture.detectChanges();
      expect(page.querySelector('gf-skeleton')).toBeNull();
      expect(button(page, 'Reabrir fecho').disabled).toBe(false);
      expect(button(page, 'Talão térmico').disabled).toBe(false);
      button(page, 'Imprimir relatório de fecho').click();
      expect(print).toHaveBeenCalledTimes(1);
    } finally {
      print.mockRestore();
    }
  });

  it.each([
    [0, savedClose],
    [503, savedClose],
    [409, null],
  ] as const)(
    'confirma o estado persistido após falha de gravação HTTP %s',
    async (status, saved) => {
      const write = new Subject<unknown>();
      const verify = new Subject<unknown>();
      api.blindCashClose.mockReturnValue(write);
      api.cashClosure.mockReturnValueOnce(of(null)).mockReturnValueOnce(verify);
      const fixture = TestBed.createComponent(Reports);
      fixture.detectChanges();
      await fixture.whenStable();
      fixture.detectChanges();
      const page = fixture.nativeElement as HTMLElement;
      const date = page.querySelector<HTMLInputElement>('#cash-date-input')!;
      const selected = date.value;
      const form = page.querySelector('form')!;
      const amounts = Array.from(form.querySelectorAll<HTMLInputElement>('input[type="number"]'));
      for (const input of amounts) enterValue(input, '12');
      const notes = form.querySelector<HTMLInputElement>('[formControlName="notes"]')!;
      enterValue(notes, 'Contagem por confirmar');
      fixture.detectChanges();
      button(page, 'Conferir e gerar relatório de fecho').click();
      fixture.detectChanges();
      expect(date.disabled).toBe(true);
      expect(form.querySelector('fieldset')?.disabled).toBe(true);
      expect(button(page, 'A conferir').disabled).toBe(true);
      enterValue(date, selected === '2026-10-21' ? '2026-10-22' : '2026-10-21', 'change');
      expect(date.value).toBe(selected);
      expect(api.cashClosure).toHaveBeenCalledTimes(1);

      write.error(new HttpErrorResponse({ status }));
      await fixture.whenStable();
      fixture.detectChanges();
      expect(form.hidden).toBe(true);
      const message = page.querySelector('gf-alert')?.textContent;
      if (status === 409) {
        expect(message).toContain('A operação entrou em conflito');
        expect(message).not.toContain('Consulte o fecho guardado');
      } else {
        expect(message).toContain('Consulte o fecho guardado');
      }
      await fixture.componentInstance.submitBlindClose();
      button(page, 'Tentar novamente').click();
      fixture.detectChanges();
      await fixture.componentInstance.submitBlindClose();
      expect(api.blindCashClose).toHaveBeenCalledTimes(1);
      expect(api.cashClosure.mock.calls).toEqual([[selected], [selected]]);

      verify.next(saved);
      await fixture.whenStable();
      fixture.detectChanges();
      expect(form.hidden).toBe(!!saved);
      if (saved) {
        expect(page.querySelector('.diff-banner')).not.toBeNull();
      } else {
        expect(amounts.map((input) => input.value)).toEqual(['12', '12', '12']);
        expect(notes.value).toBe('Contagem por confirmar');
        expect(button(page, 'Conferir e gerar relatório de fecho').disabled).toBe(false);
      }
    },
  );

  it('esconde o formulário após falha de leitura e «Tentar novamente» repete a leitura da data', async () => {
    api.cashClosure
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })))
      .mockReturnValueOnce(of(null));
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    expect(page.querySelector('form')!.hidden).toBe(true);
    const alert = page.querySelector<HTMLElement>('gf-alert [role="alert"]');
    expect(alert?.textContent).toContain('Não foi possível contactar o gabinete');
    expect(alert?.closest('.blind-box')).not.toBeNull();
    const retry = Array.from(page.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Tentar novamente'),
    )!;
    expect(api.cashClosure).toHaveBeenCalledTimes(1);

    retry.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.cashClosure).toHaveBeenCalledTimes(2);
    expect(api.cashClosure.mock.calls[1]).toEqual(api.cashClosure.mock.calls[0]);
    expect(page.querySelector('form')!.hidden).toBe(false);
  });

  it('as abas anunciam o estado ativo com aria-pressed num grupo', async () => {
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    const nav = page.querySelector('.tab-nav')!;
    expect(nav.getAttribute('role')).toBe('group');
    const tabs = Array.from(nav.querySelectorAll('button'));
    expect(tabs).toHaveLength(3);
    expect(tabs[0].getAttribute('aria-pressed')).toBe('true');
    expect(tabs[1].getAttribute('aria-pressed')).toBe('false');
    expect(tabs[2].getAttribute('aria-pressed')).toBe('false');

    tabs[1].click();
    fixture.detectChanges();

    expect(tabs[0].getAttribute('aria-pressed')).toBe('false');
    expect(tabs[1].getAttribute('aria-pressed')).toBe('true');
    expect(tabs[2].getAttribute('aria-pressed')).toBe('false');
  });

  it('mantém os indicadores durante o recálculo e só imprime após uma leitura bem-sucedida', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-11-02T12:00:00Z'));
    const first = new Subject<ActivityReport>();
    const second = new Subject<ActivityReport>();
    const recovery = new Subject<ActivityReport>();
    api.activityReport
      .mockReturnValueOnce(first)
      .mockReturnValueOnce(second)
      .mockReturnValueOnce(recovery)
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 403 })));
    const fixture = TestBed.createComponent(Reports);
    const component = fixture.componentInstance;
    component['activeTab'].set('activity');
    fixture.detectChanges();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    // First read still pending: skeleton instead of an empty report.
    expect(page.querySelector('.kpi-value')).toBeNull();
    expect(page.querySelector('section[aria-busy="true"]')).not.toBeNull();
    expect(page.querySelector('gf-skeleton')).not.toBeNull();

    first.next(report(1));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.querySelector('.kpi-value')?.textContent).toBe('1');

    const print = vi.spyOn(window, 'print').mockImplementation(() => undefined);
    const printButton = button(page, 'Imprimir relatório de atividade');
    try {
      printButton.click();
      expect(print).toHaveBeenCalledTimes(1);
      const refresh = button(page, 'Atualizar relatório');
      refresh.click();
      refresh.click();
      fixture.detectChanges();

      expect(api.activityReport).toHaveBeenCalledTimes(2);
      expect(page.querySelector('.kpi-value')?.textContent).toBe('1');
      const results = page.querySelector('section[aria-busy="true"]')!;
      expect(results.classList.contains('no-print')).toBe(true);
      expect(page.querySelector('gf-skeleton')).toBeNull();
      const status = page.querySelector('[role="status"]')!;
      expect(status.textContent).toContain('Última atualização');
      expect(status.textContent).toContain('Dados da última consulta');
      expect(status.closest('[aria-busy]')).toBeNull();
      expect(button(page, 'A calcular').disabled).toBe(true);
      expect(printButton.disabled).toBe(true);
      expect(page.querySelector('[class~="print:block!"]')).toBeNull();
      component.printA4();

      second.error(new HttpErrorResponse({ status: 0 }));
      await fixture.whenStable();
      fixture.detectChanges();
      expect(page.querySelector('.kpi-value')?.textContent).toBe('1');
      const alert = page.querySelector('[role="alert"]')!;
      expect(alert.closest('.blind-box')).not.toBeNull();
      expect(alert.textContent).toContain('Período 01/11/2026 a 02/11/2026');
      expect(alert.textContent).toContain('Não foi possível contactar o gabinete');
      expect(printButton.disabled).toBe(true);
      component.printA4();
      expect(print).toHaveBeenCalledTimes(1);

      button(page, 'Tentar novamente').click();
      expect(api.activityReport.mock.calls[2]).toEqual(api.activityReport.mock.calls[1]);
      recovery.next(report(2));
      await fixture.whenStable();
      fixture.detectChanges();
      expect(page.querySelector('.kpi-value')?.textContent).toBe('2');
      expect(printButton.disabled).toBe(false);
      expect(page.querySelector('[role="alert"]')).toBeNull();

      button(page, 'Atualizar relatório').click();
      await fixture.whenStable();
      fixture.detectChanges();
      expect(page.querySelector('.kpi-value')).toBeNull();
      expect(page.querySelector('[role="alert"]')?.textContent).toContain('Não tem permissão');
      expect(page.querySelector('[role="alert"] button')).toBeNull();
      expect(printButton.disabled).toBe(true);
    } finally {
      print.mockRestore();
      vi.useRealTimers();
    }
  });

  it('permite substituir pedidos pendentes pelos filtros e deduplica toques no mesmo período', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-11-02T12:00:00Z'));
    try {
      const first = new Subject<ActivityReport>();
      const todayReport = new Subject<ActivityReport>();
      const custom = new Subject<ActivityReport>();
      api.activityReport
        .mockReturnValueOnce(first)
        .mockReturnValueOnce(todayReport)
        .mockReturnValueOnce(custom);
      const fixture = TestBed.createComponent(Reports);
      fixture.detectChanges();
      const page = fixture.nativeElement as HTMLElement;
      button(page, 'Produtividade e vendas').click();
      fixture.detectChanges();
      expect(api.activityReport).toHaveBeenCalledTimes(1);
      expect(first.observed).toBe(true);
      for (const label of ['Hoje', 'Esta semana', 'Este mês']) {
        expect(button(page, label).disabled).toBe(false);
      }
      button(page, 'Hoje').click();
      button(page, 'Hoje').click();
      fixture.detectChanges();
      expect(first.observed).toBe(false);
      expect(api.activityReport).toHaveBeenCalledTimes(2);

      const [from, to] = Array.from(page.querySelectorAll<HTMLInputElement>('input[type="date"]'));
      expect(from.disabled).toBe(false);
      expect(to.disabled).toBe(false);
      enterValue(from, '2026-10-18', 'change');
      enterValue(to, '2026-10-19', 'change');
      fixture.detectChanges();
      button(page, 'Atualizar relatório').click();
      button(page, 'Atualizar relatório').click();
      expect(todayReport.observed).toBe(false);
      expect(api.activityReport).toHaveBeenCalledTimes(3);
      expect(from.value).toBe('2026-10-18');
      expect(to.value).toBe('2026-10-19');
      custom.next(report(3));
      first.next(report(1));
      todayReport.next(report(2));
      await fixture.whenStable();
      fixture.detectChanges();
      expect(page.querySelector('.kpi-value')?.textContent).toBe('3');
      expect(page.querySelector('section[aria-busy="true"]')).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });
});

describe('Resumo do dia (apenas Admin)', () => {
  const api = {
    cashClosure: vi.fn(),
    activityReport: vi.fn(),
    dailySummary: vi.fn(),
  };

  const sampleSummary: DailySummaryReport = {
    date: '2026-11-25',
    revenue: {
      articles: 40,
      sessions: 110,
      other: 0,
      total: 150,
    },
    sessions: {
      individual: 2,
      pack: 1,
      total: 3,
    },
    byClient: [
      {
        patientId: null,
        patientName: 'Sem cliente',
        lines: [{ description: 'Creme hidratante', quantity: 2, amount: 40 }],
        total: 40,
      },
      {
        patientId: 'p-1',
        patientName: 'Maria Costa',
        lines: [{ description: 'Sessão de fisioterapia', quantity: 1, amount: 60 }],
        total: 60,
      },
      {
        patientId: 'p-2',
        patientName: 'João Silva',
        lines: [{ description: 'Sessão de pilates', quantity: 1, amount: 50 }],
        total: 50,
      },
    ],
  };

  beforeEach(() => {
    api.cashClosure.mockReset().mockReturnValue(of(null));
    api.activityReport.mockReset().mockReturnValue(of(null));
    api.dailySummary.mockReset().mockReturnValue(of(sampleSummary));
    TestBed.configureTestingModule({
      imports: [Reports],
      providers: [
        { provide: ClinicApi, useValue: api },
        { provide: LOCALE_ID, useValue: 'pt-PT' },
      ],
    });
  });

  function setRole(roles: string[]): void {
    TestBed.inject(Session).user.set({
      id: 'user-1',
      name: 'Ana Líder',
      roles,
      clinicId: 'clinic-1',
      clinicName: 'Gabinete Central',
      timeZone: 'Europe/Lisbon',
      activeModules: ['Core', 'Reports'],
    });
  }

  it('oculta o separador Resumo do dia para a receção e não chama o endpoint', async () => {
    setRole(['Receptionist']);
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const page = fixture.nativeElement as HTMLElement;
    const tabs = Array.from(page.querySelectorAll('.tab-nav button')).map((b) =>
      b.textContent?.trim(),
    );
    expect(tabs.some((t) => t?.includes('Resumo do dia'))).toBe(false);
    expect(tabs.some((t) => t?.includes('Fecho de caixa'))).toBe(true);
    expect(api.dailySummary).not.toHaveBeenCalled();

    // Even if activeTab were forced programmatically, non-admin falls back to cash-close.
    fixture.componentInstance['activeTab'].set('daily-summary');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(fixture.componentInstance['activeTab']()).toBe('cash-close');
    expect(api.dailySummary).not.toHaveBeenCalled();
  });

  it('mostra KPIs, 2 donuts (Outros só se > 0) e tabela com Sem cliente no fim e total no tfoot', async () => {
    setRole(['Admin']);
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    button(page, 'Resumo do dia').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.dailySummary).toHaveBeenCalledTimes(1);
    expect(page.textContent).toContain('Gabinete Central');
    expect(page.textContent).toContain('150,00');

    const donuts = Array.from(page.querySelectorAll('gf-donut'));
    expect(donuts.length).toBe(2);
    expect(donuts[0].textContent).toContain('Artigos');
    expect(donuts[0].textContent).toContain('Sessões');
    expect(donuts[0].textContent).not.toContain('Outros');
    expect(donuts[1].textContent).toContain('Avulsas');
    expect(donuts[1].textContent).toContain('Packs');

    const table = page.querySelector('table.daily-summary-table')!;
    expect(table.classList.contains('table-cards')).toBe(true);
    const bodyRows = Array.from(table.querySelectorAll('tbody tr'));
    expect(bodyRows.length).toBe(3);
    expect(bodyRows[0].textContent).toContain('Maria Costa');
    expect(bodyRows[0].textContent).toContain('Sessão de fisioterapia ×1');
    expect(bodyRows[1].textContent).toContain('João Silva');
    expect(bodyRows[2].textContent).toContain('Sem cliente');
    expect(bodyRows[2].textContent).toContain('Creme hidratante ×2');

    const tfoot = table.querySelector('tfoot')!;
    expect(tfoot.textContent).toContain('Total do dia');
    expect(tfoot.textContent).toContain('150,00');
  });

  it('inclui a fatia Outros no donut de receita quando revenue.other > 0', async () => {
    setRole(['Admin']);
    api.dailySummary.mockReturnValue(
      of({
        ...sampleSummary,
        revenue: { articles: 40, sessions: 100, other: 10, total: 150 },
      }),
    );
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    button(page, 'Resumo do dia').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const revenueDonut = page.querySelectorAll('gf-donut')[0];
    expect(revenueDonut.textContent).toContain('Outros');
  });

  it('mostra erro com Tentar novamente sem apresentar 0,00 € nem donuts em caso de falha', async () => {
    setRole(['Admin']);
    api.dailySummary
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 500 })))
      .mockReturnValueOnce(of(sampleSummary));
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    button(page, 'Resumo do dia').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.querySelector('gf-alert')).not.toBeNull();
    expect(page.querySelector('gf-donut')).toBeNull();
    expect(page.querySelector('table.daily-summary-table')).toBeNull();
    expect(page.textContent).not.toContain('0,00 €');
    expect(button(page, 'Exportar CSV').disabled).toBe(true);
    expect(button(page, 'Imprimir resumo do dia (A4)').disabled).toBe(true);

    button(page, 'Tentar novamente').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.querySelector('gf-alert')).toBeNull();
    expect(page.querySelectorAll('gf-donut').length).toBe(2);
    expect(button(page, 'Exportar CSV').disabled).toBe(false);
    expect(button(page, 'Imprimir resumo do dia (A4)').disabled).toBe(false);
  });

  it('mostra estado vazio quando não há movimentos no dia', async () => {
    setRole(['Admin']);
    api.dailySummary.mockReturnValue(
      of({
        date: '2026-11-25',
        revenue: { articles: 0, sessions: 0, other: 0, total: 0 },
        sessions: { individual: 0, pack: 0, total: 0 },
        byClient: [],
      }),
    );
    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    button(page, 'Resumo do dia').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.querySelector('gf-empty-state')?.textContent).toContain('Sem movimentos neste dia');
    expect(page.querySelector('table.daily-summary-table')).toBeNull();
  });

  it('mostra esqueleto enquanto carrega e ignora respostas obsoletas ao mudar de data', async () => {
    setRole(['Admin']);
    const first = new Subject<DailySummaryReport>();
    const second = new Subject<DailySummaryReport>();
    api.dailySummary.mockReturnValueOnce(first).mockReturnValueOnce(second);

    const fixture = TestBed.createComponent(Reports);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    button(page, 'Resumo do dia').click();
    fixture.detectChanges();
    expect(page.querySelector('gf-skeleton')).not.toBeNull();
    expect(button(page, 'Exportar CSV').disabled).toBe(true);

    const dateInput = page.querySelector<HTMLInputElement>('#daily-summary-date')!;
    enterValue(dateInput, '2026-11-20', 'change');
    fixture.detectChanges();
    expect(api.dailySummary).toHaveBeenLastCalledWith('2026-11-20');

    first.next({ ...sampleSummary, revenue: { articles: 0, sessions: 999, other: 0, total: 999 } });
    second.next({ ...sampleSummary, date: '2026-11-20' });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.textContent).not.toContain('999,00');
    expect(page.textContent).toContain('150,00');
    expect(page.querySelector('gf-skeleton')).toBeNull();
  });

  it('gera CSV em UTF-8 com separador ponto e vírgula, Sem cliente no fim e proteção de fórmulas', () => {
    const csv = buildDailySummaryCsv(
      {
        ...sampleSummary,
        byClient: [
          ...sampleSummary.byClient,
          {
            patientId: 'p-3',
            patientName: '=CMD()',
            lines: [{ description: 'Artigo A', quantity: 1, amount: 12.5 }],
            total: 12.5,
          },
        ],
      },
      'Gabinete Central',
    );
    expect(csv.startsWith('\uFEFFData;Gabinete;Cliente;Conteúdo;Valor (€)\r\n')).toBe(true);
    expect(csv).toContain("'=CMD();Artigo A ×1;12,50");
    const lines = csv.trim().split('\r\n');
    expect(lines[lines.length - 2]).toContain('Sem cliente;Creme hidratante ×2;40,00');
    expect(lines[lines.length - 1]).toBe('2026-11-25;Gabinete Central;Total do dia;;150,00');
  });
});
