import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { NEVER, Observable, Subject, of, throwError } from 'rxjs';
import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { EquipmentPage } from './equipment';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import {
  Equipment,
  EquipmentUtilizationItem,
  EquipmentUtilizationPeriod,
  EquipmentUtilizationReport,
} from '../../core/models';

function item(overrides: Partial<EquipmentUtilizationItem> = {}): EquipmentUtilizationItem {
  return {
    id: 'eq-1',
    name: 'Laser 1',
    active: true,
    inMaintenance: false,
    published: true,
    publicDescription: null,
    version: 1,
    completedSessions: 4,
    scheduledSessions: 6,
    bookedHours: 3.5,
    availableHours: 40,
    utilizationPercent: 8.8,
    nextAppointmentStartsAtUtc: '2026-11-23T09:30:00.000Z',
    futureScheduledCount: 0,
    ...overrides,
  };
}

function report(
  items: EquipmentUtilizationItem[],
  period: EquipmentUtilizationPeriod = '30d',
): EquipmentUtilizationReport {
  return {
    period,
    fromDate: '2026-10-24',
    toDate: '2026-11-22',
    timeZone: 'Europe/Lisbon',
    items,
  };
}

describe('Equipamentos', () => {
  const photoEndpoint = '/api/online-booking/equipment/eq-1/photo';
  const pngBase64 = 'cGhvdG8=';
  const showModal = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'showModal');
  const api = {
    equipmentUtilization: vi.fn<
      (period?: EquipmentUtilizationPeriod) => Observable<EquipmentUtilizationReport>
    >(() => of(report([item()]))),
    saveEquipment: vi.fn<(value: unknown, original: unknown) => Observable<Equipment>>(() =>
      of({ id: 'eq-new', name: 'Laser novo', active: true, version: 1 }),
    ),
  };

  beforeEach(() => {
    vi.clearAllMocks();
    api.equipmentUtilization.mockReturnValue(of(report([item()])));
    api.saveEquipment.mockReturnValue(
      of({ id: 'eq-new', name: 'Laser novo', active: true, version: 1 }),
    );
    TestBed.configureTestingModule({
      imports: [EquipmentPage],
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: ClinicApi, useValue: api },
      ],
    });
    TestBed.inject(Session).user.set({
      id: 'user',
      name: 'Admin',
      roles: ['Admin'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
      capabilities: [],
      activeModules: ['Core'],
    });
  });

  afterEach(() => {
    TestBed.inject(HttpTestingController).verify();
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
    if (showModal) Object.defineProperty(HTMLDialogElement.prototype, 'showModal', showModal);
    else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
  });

  async function render() {
    const fixture = TestBed.createComponent(EquipmentPage);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }

  function button(el: HTMLElement, text: string): HTMLButtonElement {
    const found = Array.from(el.querySelectorAll('button')).find(
      (b) => b.textContent?.trim() === text,
    );
    if (!found) throw new Error(`Sem botão «${text}»`);
    return found as HTMLButtonElement;
  }

  function enablePhotos(): void {
    TestBed.inject(Session).user.update((user) => ({
      ...user!,
      activeModules: ['Core', 'OnlineBooking'],
    }));
    HTMLDialogElement.prototype.showModal = vi.fn();
  }

  it('abre o editor do equipamento, guarda uma fotografia e atualiza o cartão', async () => {
    enablePhotos();
    const { fixture, el } = await render();
    const http = TestBed.inject(HttpTestingController);
    http.expectNone(photoEndpoint);
    button(el.querySelector('article')!, 'Fotografia').click();
    fixture.detectChanges();
    http.expectOne({ method: 'GET', url: photoEndpoint }).flush({
      equipmentId: 'eq-1',
      pngBase64: null,
      published: false,
      version: 0,
    });
    await fixture.whenStable();
    fixture.detectChanges();
    const editor = el.querySelector<HTMLElement>('gf-online-booking-photo-editor')!;
    expect(editor.querySelector('dialog h2')?.textContent).toBe('Fotografia de Laser 1');
    vi.stubGlobal(
      'createImageBitmap',
      vi.fn().mockResolvedValue({ width: 1, height: 1, close: vi.fn() }),
    );
    vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({
      drawImage: vi.fn(),
    } as unknown as CanvasRenderingContext2D);
    vi.spyOn(HTMLCanvasElement.prototype, 'toDataURL').mockReturnValue(
      'data:image/png;base64,' + pngBase64,
    );
    const file = editor.querySelector<HTMLInputElement>('input[type="file"]')!;
    Object.defineProperty(file, 'files', {
      value: [new File(['synthetic'], 'machine.png', { type: 'image/png' })],
    });
    file.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    fixture.detectChanges();
    editor.querySelector<HTMLInputElement>('input[type="checkbox"]')!.click();
    fixture.detectChanges();
    button(editor, 'Guardar fotografia').click();
    const save = http.expectOne({ method: 'PUT', url: photoEndpoint });
    expect(save.request.body).toEqual({ pngBase64, published: true, remove: false, version: 0 });
    save.flush({ equipmentId: 'eq-1', pngBase64, published: true, version: 1 });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(el.querySelector('gf-online-booking-photo-editor')).toBeNull();
    expect(el.querySelector('article img')?.getAttribute('src')).toBe(
      'data:image/png;base64,' + pngBase64,
    );
  });

  it('omite a gestão de fotografias sem licença de Marcação online', async () => {
    const { el } = await render();
    expect(el.querySelector('article')?.textContent).not.toContain('Fotografia');
    TestBed.inject(HttpTestingController).expectNone(photoEndpoint);
  });

  it.each([
    [403, 'Não tem permissão para esta ação.'],
    [404, 'O registo pedido não está disponível.'],
  ])('permite fechar o editor quando o acesso à fotografia devolve %i', async (status, message) => {
    enablePhotos();
    const { fixture, el } = await render();
    button(el, 'Fotografia').click();
    fixture.detectChanges();
    TestBed.inject(HttpTestingController)
      .expectOne(photoEndpoint)
      .flush(null, { status, statusText: 'Unavailable' });
    await fixture.whenStable();
    fixture.detectChanges();
    const editor = el.querySelector<HTMLElement>('gf-online-booking-photo-editor')!;
    expect(editor.querySelector('gf-alert')?.textContent).toContain(message);
    button(editor, 'Fechar').click();
    fixture.detectChanges();
    expect(el.querySelector('gf-online-booking-photo-editor')).toBeNull();
    expect(button(el, 'Editar')).toBeDefined();
  });

  it('mostra os cartões com estado, taxa de utilização e próxima marcação', async () => {
    const { el } = await render();
    expect(el.querySelector('gf-page-header h1')?.textContent).toContain('Equipamentos');
    const badges = Array.from(el.querySelectorAll('article gf-badge')).map((b) =>
      b.textContent?.trim(),
    );
    expect(badges).toEqual(['Ativo', 'Visível na página pública']);
    expect(el.textContent).toContain('Taxa de utilização');
    expect(el.textContent).toMatch(/8[.,]8 %/);
    expect(el.querySelector('[role="progressbar"]')).not.toBeNull();
    expect(el.textContent).toContain('Sessões realizadas');
    expect(el.textContent).toMatch(/3[.,]5 h/);
    expect(el.textContent).toContain('23 de novembro');
    expect(el.textContent).toContain('Horas agendadas vs. disponibilidade do período');
    expect(api.equipmentUtilization).toHaveBeenCalledWith('30d');
  });

  it('troca o período sem esqueletos e atualiza o intervalo visível', async () => {
    const { fixture, el } = await render();
    api.equipmentUtilization.mockReturnValue(
      of({ ...report([], '7d'), fromDate: '2026-11-16', toDate: '2026-11-22' }),
    );
    button(el, 'Últimos 7 dias').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.equipmentUtilization).toHaveBeenLastCalledWith('7d');
    // Sem repintura de esqueletos durante a troca de período.
    expect(el.querySelectorAll('gf-skeleton').length).toBe(0);
    expect(el.textContent).toContain('Ainda não há equipamentos');
    button(el, 'Mês atual').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.equipmentUtilization).toHaveBeenLastCalledWith('month');
  });

  it('cancela pedidos de período substituídos e repete falhas sem esqueletos', async () => {
    const sevenDays = new Subject<EquipmentUtilizationReport>();
    const month = new Subject<EquipmentUtilizationReport>();
    const retryRequest = new Subject<EquipmentUtilizationReport>();
    api.equipmentUtilization
      .mockReturnValueOnce(of(report([item()])))
      .mockReturnValueOnce(sevenDays)
      .mockReturnValueOnce(month)
      .mockReturnValueOnce(retryRequest);
    const { fixture, el } = await render();
    button(el, 'Últimos 7 dias').click();
    fixture.detectChanges();
    button(el, 'Mês atual').click();
    fixture.detectChanges();
    // O pedido de 7 dias foi substituído: a subscrição é cancelada.
    expect(sevenDays.observed).toBe(false);
    expect(month.observed).toBe(true);
    month.error(new HttpErrorResponse({ status: 500, statusText: 'Erro' }));
    await fixture.whenStable();
    fixture.detectChanges();
    // Os cartões anteriores continuam visíveis; sem esqueletos.
    expect(el.querySelectorAll('gf-skeleton')).toHaveLength(0);
    expect(el.querySelector('article')).not.toBeNull();
    button(el, 'Tentar novamente').click();
    fixture.detectChanges();
    expect(el.querySelectorAll('gf-skeleton')).toHaveLength(0);
    expect(el.querySelector('article')).not.toBeNull();
    retryRequest.next(report([item({ name: 'Laser recuperado' })], 'month'));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(el.textContent).toContain('Laser recuperado');
  });

  it('mostra — e nota quando não há disponibilidade no período', async () => {
    api.equipmentUtilization.mockReturnValue(
      of(report([item({ utilizationPercent: null, availableHours: 0, bookedHours: 0 })])),
    );
    const { el } = await render();
    expect(el.textContent).toContain('Sem disponibilidade configurada no período');
    expect(el.querySelector('[role="progressbar"]')).toBeNull();
    expect(el.textContent).not.toContain('NaN');
  });

  it('alerta sobre marcações futuras quando o equipamento está em manutenção', async () => {
    api.equipmentUtilization.mockReturnValue(
      of(
        report([
          item({ inMaintenance: true, futureScheduledCount: 2 }),
          item({
            id: 'eq-2',
            name: 'Cama de jacquet',
            inMaintenance: true,
            futureScheduledCount: 1,
          }),
        ]),
      ),
    );
    const { el } = await render();
    const alerts = Array.from(el.querySelectorAll('gf-alert'));
    expect(alerts.length).toBe(2);
    expect(el.textContent).toContain(
      'Existem 2 marcações futuras associadas a este equipamento em manutenção.',
    );
    expect(el.textContent).toContain(
      'Existe 1 marcação futura associada a este equipamento em manutenção.',
    );
    const badges = Array.from(el.querySelectorAll('article gf-badge')).map((b) =>
      b.textContent?.trim(),
    );
    expect(badges).toContain('Em manutenção');
  });

  it('cria equipamento em manutenção com estado ativo e manutenção', async () => {
    api.saveEquipment.mockReturnValue(
      of({ id: 'eq-new', name: 'Nova máquina', active: true, inMaintenance: true, version: 1 }),
    );
    const { fixture, el } = await render();
    button(el, 'Novo equipamento').click();
    fixture.detectChanges();
    const form = el.querySelector<HTMLFormElement>('form')!;
    const name = form.querySelector<HTMLInputElement>('input[formcontrolname="name"]')!;
    name.value = 'Nova máquina';
    name.dispatchEvent(new Event('input'));
    const state = form.querySelector<HTMLSelectElement>('select[formcontrolname="state"]')!;
    state.value = 'maintenance';
    state.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    form.dispatchEvent(new Event('submit'));
    await fixture.whenStable();
    expect(api.saveEquipment).toHaveBeenCalledWith(
      expect.objectContaining({ name: 'Nova máquina', active: true, inMaintenance: true }),
      null,
    );
    for (const call of api.saveEquipment.mock.calls) {
      const value = call[0] as unknown as { active: boolean; inMaintenance?: boolean };
      expect(value.active === false && value.inMaintenance === true).toBe(false);
    }
  });

  it('criação só oferece estados ativos e envia um único POST', async () => {
    const { fixture, el } = await render();
    button(el, 'Novo equipamento').click();
    fixture.detectChanges();
    const form = el.querySelector<HTMLFormElement>('form')!;
    const state = form.querySelector<HTMLSelectElement>('select[formcontrolname="state"]')!;
    const options = Array.from(state.options).map((o) => o.value);
    expect(options).toEqual(['active', 'maintenance']);
    const name = form.querySelector<HTMLInputElement>('input[formcontrolname="name"]')!;
    name.value = 'Nova máquina';
    name.dispatchEvent(new Event('input'));
    state.value = 'maintenance';
    state.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    form.dispatchEvent(new Event('submit'));
    await fixture.whenStable();
    expect(api.saveEquipment).toHaveBeenCalledTimes(1);
    expect(api.saveEquipment).toHaveBeenCalledWith(
      expect.objectContaining({ name: 'Nova máquina', active: true, inMaintenance: true }),
      null,
    );
  });

  it('edição continua a oferecer os três estados', async () => {
    const { fixture, el } = await render();
    button(el, 'Editar').click();
    fixture.detectChanges();
    const form = el.querySelector<HTMLFormElement>('form')!;
    const state = form.querySelector<HTMLSelectElement>('select[formcontrolname="state"]')!;
    const options = Array.from(state.options).map((o) => o.value);
    expect(options).toEqual(['active', 'maintenance', 'inactive']);
  });

  it('edita um equipamento e envia a versão atual', async () => {
    api.saveEquipment.mockReturnValue(of(item({ version: 2 })));
    const { fixture, el } = await render();
    button(el, 'Editar').click();
    fixture.detectChanges();
    const form = el.querySelector<HTMLFormElement>('form')!;
    const name = form.querySelector<HTMLInputElement>('input[formcontrolname="name"]')!;
    name.value = 'Laser 1 editado';
    name.dispatchEvent(new Event('input'));
    form.dispatchEvent(new Event('submit'));
    await fixture.whenStable();
    expect(api.saveEquipment).toHaveBeenCalledWith(
      expect.objectContaining({ name: 'Laser 1 editado', active: true, inMaintenance: false }),
      expect.objectContaining({ id: 'eq-1', version: 1 }),
    );
  });

  it('mostra erro com nova tentativa e recupera ao carregar', async () => {
    api.equipmentUtilization
      .mockReturnValueOnce(
        throwError(() => new HttpErrorResponse({ status: 500, statusText: 'Erro' })),
      )
      .mockReturnValue(of(report([item()])));
    const { fixture, el } = await render();
    expect(el.textContent).toContain('Tentar novamente');
    button(el, 'Tentar novamente').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.equipmentUtilization).toHaveBeenCalledTimes(2);
    expect(el.querySelector('article')).not.toBeNull();
  });

  it('mostra estado vazio com ação para criar o primeiro equipamento', async () => {
    api.equipmentUtilization.mockReturnValue(of(report([])));
    const { fixture, el } = await render();
    expect(el.textContent).toContain('Ainda não há equipamentos');
    button(el, 'Novo equipamento').click();
    fixture.detectChanges();
    expect(el.querySelector('input[formcontrolname="name"]')).not.toBeNull();
  });

  it('mostra esqueletos anunciados durante o primeiro carregamento', async () => {
    api.equipmentUtilization.mockReturnValue(NEVER as never);
    const fixture = TestBed.createComponent(EquipmentPage);
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('.sr-only[role="status"]')?.textContent).toContain('A carregar');
    expect(el.querySelectorAll('gf-skeleton').length).toBeGreaterThan(0);
    fixture.destroy();
  });
});
