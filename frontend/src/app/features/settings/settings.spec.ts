import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { NEVER, of, throwError } from 'rxjs';
import { HttpErrorResponse } from '@angular/common/http';
import { Settings } from './settings';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';

describe('Configuração de contas da organização', () => {
  const empty = { items: [], page: 1, pageSize: 10, totalCount: 0, totalPages: 1 };
  const api = {
    workspace: vi.fn(() => of({ id: 'clinic', name: 'Gabinete', timeZone: 'Europe/Lisbon' })),
    servicesPage: vi.fn(() => of(empty)),
    practitionersPage: vi.fn(() => of(empty)),
    catalogTypes: vi.fn(() => of([])),
    equipment: vi.fn(() => of([])),
  };
  beforeEach(() => {
    vi.clearAllMocks();
    TestBed.configureTestingModule({
      imports: [Settings],
      providers: [provideRouter([]), { provide: ClinicApi, useValue: api }],
    });
    TestBed.inject(Session).user.set({
      id: 'user',
      name: 'Líder',
      roles: ['Admin'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
      organizationId: 'company',
      organizationRole: 'Leader',
      capabilities: ['Team.Manage', 'Availability.Manage'],
      activeModules: ['Core'],
    });
  });
  it('apresenta criação de contas ao líder sem a lista redundante de perfis', async () => {
    const fixture = TestBed.createComponent(Settings);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('a[href="/funcionarios"]')?.textContent).toContain(
      'Criar e gerir funcionários',
    );
    expect(page.querySelector('a[href="/horarios"]')).not.toBeNull();
    expect(page.querySelector('#workspace-practitioners')).toBeNull();
    expect(api.practitionersPage).not.toHaveBeenCalled();
  });
  it('mostra esqueletos com estado anunciado enquanto carrega o gabinete e os serviços', async () => {
    api.workspace.mockReturnValueOnce(NEVER as never);
    api.servicesPage.mockReturnValueOnce(NEVER as never);
    const fixture = TestBed.createComponent(Settings);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const status = Array.from(page.querySelectorAll('.sr-only[role="status"]')).map((p) =>
      p.textContent?.trim(),
    );
    expect(status).toContain('A carregar dados do gabinete.');
    expect(status).toContain('A carregar serviços.');
    expect(page.querySelectorAll('gf-skeleton').length).toBeGreaterThan(0);
    expect(page.querySelector('.loading')).toBeNull();
  });
  it('usa cabeçalho de página, estado vazio, uma ação principal e campos de 16px', async () => {
    const fixture = TestBed.createComponent(Settings);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('gf-page-header h1')?.textContent).toContain('Configuração');
    expect(page.querySelector('gf-page-header a[href="/agenda"]')).not.toBeNull();
    expect(page.querySelector('#workspace-services gf-empty-state')?.textContent).toContain(
      'Ainda não existem serviços',
    );
    expect(page.querySelectorAll('.primary').length).toBe(0);
    const primaries = () =>
      Array.from(page.querySelectorAll<HTMLButtonElement>('button[gfButton]')).filter((b) =>
        b.classList.contains('bg-brand-700'),
      );
    expect(primaries().map((b) => b.textContent?.trim())).toEqual(['Novo serviço']);
    primaries()[0].click();
    fixture.detectChanges();
    expect(primaries().map((b) => b.textContent?.trim())).toEqual(['Adicionar serviço']);
    const fields = page.querySelectorAll(
      'input:not([type="checkbox"]):not([type="radio"]), select, textarea',
    );
    expect(fields.length).toBeGreaterThan(0);
    fields.forEach((field) => expect(field.classList).toContain('text-base'));
  });
  it('não concede criação de contas a um responsável de gabinete sem liderança', async () => {
    TestBed.inject(Session).user.update((user) => ({
      ...user!,
      organizationRole: 'Member',
      capabilities: ['Availability.Manage'],
    }));
    const fixture = TestBed.createComponent(Settings);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('a[href="/funcionarios"]')).toBeNull();
    expect(page.textContent).toContain('pertencem ao líder da organização');
  });
});

describe('Máquinas na configuração', () => {
  const laser = { id: 'laser', name: 'Laser 1', active: true, version: 1 };
  const old = { id: 'old', name: 'Laser antigo', active: false, version: 3 };
  const service = {
    id: 'svc',
    name: 'Depilação',
    durationMinutes: 30,
    price: 40,
    active: true,
    version: 2,
    typeId: null,
    equipmentId: 'old',
  };
  const page = (items: unknown[]) => ({
    items,
    page: 1,
    pageSize: 10,
    totalCount: items.length,
    totalPages: 1,
  });
  let api: Record<string, ReturnType<typeof vi.fn>>;
  beforeEach(() => {
    api = {
      workspace: vi.fn(() => of({ id: 'clinic', name: 'Gabinete', timeZone: 'Europe/Lisbon' })),
      servicesPage: vi.fn(() => of(page([service]))),
      practitionersPage: vi.fn(() => of(page([]))),
      catalogTypes: vi.fn(() => of([])),
      equipment: vi.fn(() => of([laser, old])),
      saveEquipment: vi.fn(() => of(laser)),
      updateService: vi.fn(() => of(service)),
      createService: vi.fn(() => of(service)),
    };
    TestBed.configureTestingModule({
      imports: [Settings],
      providers: [provideRouter([]), { provide: ClinicApi, useValue: api }],
    });
    TestBed.inject(Session).user.set({
      id: 'user',
      name: 'Líder',
      roles: ['Admin'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
      capabilities: [],
      activeModules: ['Core'],
    });
  });
  async function render() {
    const fixture = TestBed.createComponent(Settings);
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

  it('mostra a máquina do serviço e oferece só máquinas ativas mais a atual desativada', async () => {
    const { fixture, el } = await render();
    expect(el.textContent).toContain('Laser antigo (desativada)');
    button(el, 'Editar').click();
    fixture.detectChanges();
    const options = Array.from(
      el.querySelectorAll<HTMLOptionElement>('select[formcontrolname="equipmentId"] option'),
    );
    expect(options.map((o) => o.textContent?.trim())).toEqual([
      'Nenhuma',
      'Laser 1',
      'Laser antigo (desativada)',
    ]);
  });

  it('guarda o serviço enviando a máquina escolhida ou null para nenhuma', async () => {
    const { fixture, el } = await render();
    button(el, 'Editar').click();
    fixture.detectChanges();
    const select = el.querySelector<HTMLSelectElement>('select[formcontrolname="equipmentId"]')!;
    select.value = 'laser';
    select.dispatchEvent(new Event('change'));
    el.querySelector<HTMLFormElement>('#service-create-form form')!.dispatchEvent(
      new Event('submit'),
    );
    await fixture.whenStable();
    expect(api['updateService']).toHaveBeenCalledWith(
      service,
      expect.objectContaining({ equipmentId: 'laser', typeId: null }),
    );

    // The form closed after saving; reopen it and pick «Nenhuma».
    button(el, 'Editar').click();
    fixture.detectChanges();
    const reopened = el.querySelector<HTMLSelectElement>('select[formcontrolname="equipmentId"]')!;
    reopened.value = '';
    reopened.dispatchEvent(new Event('change'));
    el.querySelector<HTMLFormElement>('#service-create-form form')!.dispatchEvent(
      new Event('submit'),
    );
    await fixture.whenStable();
    expect(api['updateService']).toHaveBeenLastCalledWith(
      service,
      expect.objectContaining({ equipmentId: null }),
    );
  });

  it('desativa e reativa sem confirmação, preservando o nome', async () => {
    const { fixture, el } = await render();
    button(el, 'Desativar').click();
    await fixture.whenStable();
    expect(api['saveEquipment']).toHaveBeenCalledWith({ name: 'Laser 1', active: false }, laser);
    button(el, 'Reativar').click();
    await fixture.whenStable();
    expect(api['saveEquipment']).toHaveBeenLastCalledWith(
      { name: 'Laser antigo', active: true },
      old,
    );
  });

  it('conserva o nome escrito quando a gravação falha', async () => {
    api['saveEquipment'].mockReturnValue(
      throwError(
        () =>
          new HttpErrorResponse({
            status: 409,
            error: { detail: 'Já existe uma máquina com este nome no gabinete.' },
          }),
      ),
    );
    const { fixture, el } = await render();
    const input = el.querySelector<HTMLInputElement>('input[placeholder="Ex.: Laser 1"]')!;
    input.value = 'Laser 1';
    input.dispatchEvent(new Event('input'));
    button(el, 'Adicionar máquina').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(input.value).toBe('Laser 1');
    expect(el.querySelector('[role="alert"]')?.textContent).toBeTruthy();
  });

  it('distingue erro de carregamento de ausência de máquinas', async () => {
    api['equipment'].mockReturnValue(throwError(() => new HttpErrorResponse({ status: 500 })));
    const { el } = await render();
    expect(el.textContent).not.toContain('Ainda não há máquinas');
    expect(button(el, 'Tentar novamente')).toBeTruthy();
  });
});
