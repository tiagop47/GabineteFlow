import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
import { NEVER, of, Subject, throwError } from 'rxjs';
import { HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { Settings } from './settings';
import { SettingsCatalogTypesSection } from './settings-catalog-types-section';
import { SettingsPractitionersSection } from './settings-practitioners-section';
import { ClinicApi } from '../../core/clinic-api';
import { CatalogType, Equipment, Practitioner } from '../../core/models';
import { Session } from '../../core/auth';
import { ToastService } from '../../shared/ui/toast';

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
    // The header carries no shortcut unrelated to the screen; each tab has its own main action.
    expect(page.querySelector('gf-page-header a, gf-page-header button')).toBeNull();
    expect(page.querySelector('#workspace-services gf-empty-state')?.textContent).toContain(
      'Ainda não existem serviços',
    );
    expect(page.querySelectorAll('.primary').length).toBe(0);
    const servicesPanel = page.querySelector<HTMLElement>('#workspace-services')!;
    const primaries = () =>
      Array.from(servicesPanel.querySelectorAll<HTMLButtonElement>('button[gfButton]')).filter(
        (b) => b.classList.contains('bg-brand-700'),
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
  it('navega entre secções com setas, Home e End, movendo a seleção e o foco', async () => {
    const fixture = TestBed.createComponent(Settings);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const tab = (id: string) => page.querySelector<HTMLButtonElement>(`#settings-tab-${id}`)!;
    const activeTabId = () => {
      const selected = page.querySelector('[role="tab"][aria-selected="true"]');
      return selected?.id.replace('settings-tab-', '');
    };
    const press = async (id: string, keyName: string) => {
      tab(id).dispatchEvent(new KeyboardEvent('keydown', { key: keyName, bubbles: true }));
      await fixture.whenStable();
      fixture.detectChanges();
    };

    await press('servicos', 'ArrowRight');
    expect(activeTabId()).toBe('maquinas');
    expect(document.activeElement).toBe(tab('maquinas'));

    await press('maquinas', 'End');
    expect(activeTabId()).toBe('gabinete');
    expect(document.activeElement).toBe(tab('gabinete'));

    await press('gabinete', 'ArrowLeft');
    expect(activeTabId()).toBe('equipa');
    expect(document.activeElement).toBe(tab('equipa'));

    await press('equipa', 'Home');
    expect(activeTabId()).toBe('servicos');
    expect(document.activeElement).toBe(tab('servicos'));

    await press('servicos', 'ArrowLeft');
    expect(activeTabId()).toBe('gabinete');
    expect(document.activeElement).toBe(tab('gabinete'));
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
    const el = fixture.nativeElement as HTMLElement;
    const eqPanel = el.querySelector<HTMLElement>('#settings-panel-maquinas')!;
    const eqButton = (text: string): HTMLButtonElement => {
      const found = Array.from(eqPanel.querySelectorAll('button')).find(
        (b) => b.textContent?.trim() === text,
      );
      if (!found) throw new Error(`Sem botão «${text}» no painel de máquinas`);
      return found as HTMLButtonElement;
    };
    return { fixture, el, eqPanel, eqButton };
  }
  function button(el: HTMLElement, text: string): HTMLButtonElement {
    const found = Array.from(el.querySelectorAll('button')).find(
      (b) => b.textContent?.trim() === text,
    );
    if (!found) throw new Error(`Sem botão «${text}»`);
    return found as HTMLButtonElement;
  }

  it('pede nome, duração e valor primeiro e reserva o ícone de adição para criar serviços', async () => {
    const { fixture, el } = await render();
    const form = () => el.querySelector<HTMLFormElement>('#service-create-form form')!;
    button(el, 'Novo serviço').click();
    fixture.detectChanges();

    const fields = Array.from(form().querySelectorAll('[formcontrolname]'));
    expect(fields.slice(0, 3).map((field) => field.getAttribute('formcontrolname'))).toEqual([
      'name',
      'durationMinutes',
      'price',
    ]);
    expect(form().querySelector('button[type="submit"] gf-icon[name="plus"]')).not.toBeNull();
    expect(form().querySelector('#service-type-select option[value="__NEW__"]')).toBeNull();
    button(form(), 'Criar novo tipo').click();
    fixture.detectChanges();
    expect(button(form(), 'Criar e selecionar')).toBeDefined();

    button(form(), 'Cancelar').click();
    fixture.detectChanges();
    button(form(), 'Cancelar').click();
    fixture.detectChanges();
    button(el, 'Editar').click();
    fixture.detectChanges();
    expect(button(form(), 'Guardar serviço').querySelector('gf-icon')).toBeNull();
  });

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
    fixture.detectChanges();
    const machineOnly = el.querySelector<HTMLInputElement>('input[formcontrolname="machineOnly"]')!;
    machineOnly.click();
    el.querySelector<HTMLFormElement>('#service-create-form form')!.dispatchEvent(
      new Event('submit'),
    );
    await fixture.whenStable();
    expect(api['updateService']).toHaveBeenCalledWith(
      service,
      expect.objectContaining({ equipmentId: 'laser', typeId: null, occupiesPractitioner: false }),
    );

    // The form closed after saving; reopen it and pick «Nenhuma».
    button(el, 'Editar').click();
    fixture.detectChanges();
    const reopened = el.querySelector<HTMLSelectElement>('select[formcontrolname="equipmentId"]')!;
    reopened.value = '';
    reopened.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(el.querySelector('input[formcontrolname="machineOnly"]')).toBeNull();
    el.querySelector<HTMLFormElement>('#service-create-form form')!.dispatchEvent(
      new Event('submit'),
    );
    await fixture.whenStable();
    expect(api['updateService']).toHaveBeenLastCalledWith(
      service,
      expect.objectContaining({ equipmentId: null, occupiesPractitioner: true }),
    );
  });

  it('apresenta as máquinas em modo só de leitura com nome, estado e ligação para gerir em Máquinas', async () => {
    const maintenance: Equipment = {
      id: 'maint',
      name: 'Cabine UV 2',
      active: true,
      inMaintenance: true,
      version: 1,
    };
    api['equipment'].mockReturnValue(of([laser, maintenance, old]));
    const { eqPanel } = await render();
    expect(eqPanel.textContent).toContain('Laser 1');
    expect(eqPanel.textContent).toContain('Cabine UV 2');
    expect(eqPanel.textContent).toContain('Laser antigo');
    const badges = Array.from(eqPanel.querySelectorAll('gf-badge')).map((b) =>
      b.textContent?.trim(),
    );
    expect(badges).toEqual(['Ativa', 'Em manutenção', 'Inativa']);
    expect(eqPanel.querySelector('form')).toBeNull();
    expect(Array.from(eqPanel.querySelectorAll('button'))).toEqual([]);
    const manageLink = eqPanel.querySelector<HTMLAnchorElement>('a[href="/equipamentos"]');
    expect(manageLink?.textContent?.trim()).toBe('Gerir em Máquinas');
  });

  it('oculta a ligação «Gerir em Máquinas» para utilizadores sem permissão de administrador', async () => {
    TestBed.inject(Session).user.update((user) => ({ ...user!, roles: ['Reception'] }));
    const { eqPanel } = await render();
    expect(eqPanel.textContent).toContain('Laser 1');
    expect(eqPanel.querySelector('a[href="/equipamentos"]')).toBeNull();
  });

  it('anuncia a carga das máquinas antes de mostrar a lista vazia com ligação de gestão', async () => {
    const pending = new Subject<Equipment[]>();
    api['equipment'].mockReturnValue(pending);
    const { fixture, eqPanel } = await render();
    expect(eqPanel.querySelector('[role="status"]')?.textContent).toContain(
      'A carregar as máquinas',
    );
    expect(eqPanel.querySelector('gf-skeleton')).not.toBeNull();
    expect(eqPanel.textContent).not.toContain('Ainda não há máquinas');
    pending.next([]);
    pending.complete();
    fixture.detectChanges();
    expect(eqPanel.querySelector('gf-skeleton')).toBeNull();
    expect(eqPanel.textContent).toContain('Ainda não há máquinas');
    expect(
      eqPanel
        .querySelector<HTMLAnchorElement>('gf-empty-state a[href="/equipamentos"]')
        ?.textContent?.trim(),
    ).toBe('Gerir em Máquinas');
  });

  it('distingue erro de carregamento de ausência de máquinas', async () => {
    api['equipment'].mockReturnValue(throwError(() => new HttpErrorResponse({ status: 500 })));
    const { el } = await render();
    expect(el.textContent).not.toContain('Ainda não há máquinas');
    expect(button(el, 'Tentar novamente')).toBeTruthy();
  });
});

describe('Separadores de tipos de catálogo', () => {
  const serviceType = {
    id: 'type-svc',
    kind: 'Service' as const,
    name: 'Consulta',
    active: true,
    version: 1,
  };
  const practitionerType = {
    id: 'type-prac',
    kind: 'Practitioner' as const,
    name: 'Osteopatia',
    active: true,
    version: 1,
  };
  const emptyPage = { items: [], page: 1, pageSize: 10, totalCount: 0, totalPages: 1 };
  const api = {
    workspace: vi.fn(() => of({ id: 'clinic', name: 'Gabinete', timeZone: 'Europe/Lisbon' })),
    servicesPage: vi.fn(() => of(emptyPage)),
    practitionersPage: vi.fn(() => of(emptyPage)),
    catalogTypes: vi.fn(() => of([serviceType, practitionerType])),
    equipment: vi.fn(() => of([])),
    saveCatalogType: vi.fn(() => of(undefined)),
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
      capabilities: ['Team.Manage'],
      activeModules: ['Core'],
    });
  });

  async function render() {
    const fixture = TestBed.createComponent(Settings);
    fixture.detectChanges();
    await fixture.whenStable();
    const root: HTMLElement = fixture.nativeElement;
    const tab = (id: string) => root.querySelector<HTMLButtonElement>('#' + id)!;
    const services = tab('service-types-tab');
    const specialties = tab('practitioner-types-tab');
    const panel = root.querySelector<HTMLElement>('#catalog-types-panel')!;
    const input = () => panel.querySelector<HTMLInputElement>('input[formControlName="name"]');
    const button = (name: string) =>
      Array.from(panel.querySelectorAll('button')).find(
        (item) => item.textContent?.trim() === name,
      )!;
    const rootButton = (name: string) =>
      Array.from(root.querySelectorAll('button')).find(
        (item) => item.textContent?.trim() === name,
      )!;

    async function openForm() {
      if (!panel.querySelector('#catalog-types-form form')) {
        rootButton('Novo tipo').click();
        fixture.detectChanges();
        await fixture.whenStable();
        fixture.detectChanges();
      }
    }

    function setName(name: string) {
      const field = input();
      if (!field) throw new Error('Formulário de tipo fechado');
      field.value = name;
      field.dispatchEvent(new Event('input', { bubbles: true }));
    }

    async function submit(name: string) {
      await openForm();
      setName(name);
      panel.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
      await fixture.whenStable();
      fixture.detectChanges();
    }

    return { fixture, services, specialties, panel, input, button, openForm, submit };
  }

  it('recupera os tipos após erro de carga sem mostrar o estado vazio', async () => {
    api.catalogTypes.mockReturnValueOnce(
      throwError(() => new HttpErrorResponse({ status: 500 })) as never,
    );
    const { fixture, panel } = await render();
    fixture.detectChanges();
    expect(panel.textContent).not.toContain('Ainda não tem tipos de serviço criados.');
    const retry = Array.from(fixture.nativeElement.querySelectorAll('gf-alert button')).find((b) =>
      (b as HTMLElement).textContent?.includes('Atualizar tipos'),
    ) as HTMLButtonElement;
    expect(retry).toBeDefined();
    retry.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).not.toContain('Atualizar tipos');
    expect(panel.textContent).toContain('Consulta');
  });

  it('filtra os tipos e muda a seleção e o foco com as setas', async () => {
    const { fixture, services, specialties, panel } = await render();
    expect(panel.textContent).toContain('Consulta');
    expect(panel.textContent).not.toContain('Osteopatia');
    expect(services.tabIndex).toBe(0);
    expect(specialties.tabIndex).toBe(-1);

    services.focus();
    services.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }));
    fixture.detectChanges();
    expect(specialties.ownerDocument.activeElement).toBe(specialties);
    expect(specialties.getAttribute('aria-selected')).toBe('true');
    expect(specialties.tabIndex).toBe(0);
    expect(services.tabIndex).toBe(-1);
    expect(panel.textContent).toContain('Osteopatia');
    expect(panel.textContent).not.toContain('Consulta');

    services.click();
    fixture.detectChanges();
    expect(services.getAttribute('aria-selected')).toBe('true');
    expect(panel.textContent).toContain('Consulta');
  });

  it('guarda novas especialidades sucessivas com o tipo do separador selecionado', async () => {
    const { fixture, specialties, submit } = await render();
    specialties.click();
    fixture.detectChanges();

    await submit('Acupuntura');
    await submit('Cardiologia');
    expect(api.saveCatalogType).toHaveBeenNthCalledWith(
      1,
      { kind: 'Practitioner', name: 'Acupuntura' },
      null,
    );
    expect(api.saveCatalogType).toHaveBeenNthCalledWith(
      2,
      { kind: 'Practitioner', name: 'Cardiologia' },
      null,
    );
  });

  it('mantém o tipo ao editar e ao criar depois de guardar ou cancelar', async () => {
    const { fixture, specialties, panel, button, submit, input, openForm } = await render();
    specialties.click();
    fixture.detectChanges();
    button('Editar tipo').click();
    fixture.detectChanges();
    expect(panel.querySelector('fieldset')?.textContent).toContain('Especialidade');
    expect(input()?.value).toBe('Osteopatia');

    await submit('Osteopatia clínica');
    expect(api.saveCatalogType).toHaveBeenNthCalledWith(
      1,
      { kind: 'Practitioner', name: 'Osteopatia clínica' },
      practitionerType,
    );

    button('Editar tipo').click();
    fixture.detectChanges();
    button('Cancelar').click();
    fixture.detectChanges();
    await openForm();
    expect(input()?.value).toBe('');
    await submit('Nutrição');
    expect(api.saveCatalogType).toHaveBeenNthCalledWith(
      2,
      { kind: 'Practitioner', name: 'Nutrição' },
      null,
    );
  });

  it('termina a edição ao mudar de separador e deixa criar no novo tipo', async () => {
    const { fixture, services, specialties, button, submit, input, openForm } = await render();
    button('Editar tipo').click();
    fixture.detectChanges();
    await openForm();
    expect(input()?.value).toBe('Consulta');

    services.click();
    fixture.detectChanges();
    specialties.click();
    fixture.detectChanges();
    await openForm();
    expect(input()?.value).toBe('');

    await submit('Dermatologia');
    expect(api.saveCatalogType).toHaveBeenCalledExactlyOnceWith(
      { kind: 'Practitioner', name: 'Dermatologia' },
      null,
    );
  });
});

describe('Serviços ativos/inativos, descrição e tipos arquivados', () => {
  const activeType = {
    id: 't-active',
    kind: 'Service' as const,
    name: 'Fisioterapia',
    active: true,
    version: 1,
  };
  const archivedType = {
    id: 't-archived',
    kind: 'Service' as const,
    name: 'Terapia antiga',
    active: false,
    version: 2,
  };
  const activeService = {
    id: 'svc-1',
    name: 'Avaliação',
    description: 'Consulta inicial',
    durationMinutes: 45,
    price: 50,
    active: true,
    version: 3,
    typeId: 't-archived',
    equipmentId: null,
  };
  const inactiveService = {
    id: 'svc-2',
    name: 'Serviço antigo',
    description: null,
    durationMinutes: 30,
    price: 30,
    active: false,
    version: 4,
    typeId: null,
    equipmentId: null,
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
      servicesPage: vi.fn(() => of(page([activeService, inactiveService]))),
      practitionersPage: vi.fn(() => of(page([]))),
      catalogTypes: vi.fn(() => of([activeType, archivedType])),
      equipment: vi.fn(() => of([])),
      setServiceActive: vi.fn(() => of({ ...activeService, active: false, version: 4 })),
      setCatalogTypeActive: vi.fn(() => of({ ...activeType, active: false, version: 2 })),
      createService: vi.fn(() => of(activeService)),
      updateService: vi.fn(() => of(activeService)),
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
      organizationId: 'company',
      organizationRole: 'Leader',
      capabilities: ['Team.Manage'],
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

  it('filtra serviços por estado, pede confirmação para desativar e trata 412', async () => {
    const { fixture, el } = await render();
    expect(api['servicesPage']).toHaveBeenCalledWith('', 1, 10, 'all');
    expect(el.querySelector('#workspace-services')?.textContent).toContain('Ativo');
    expect(el.querySelector('#workspace-services')?.textContent).toContain('Inativo');

    button(el, 'Ativos').click();
    fixture.detectChanges();
    await fixture.whenStable();
    expect(api['servicesPage']).toHaveBeenLastCalledWith('', 1, 10, 'active');

    button(el, 'Inativos').click();
    fixture.detectChanges();
    await fixture.whenStable();
    expect(api['servicesPage']).toHaveBeenLastCalledWith('', 1, 10, 'inactive');

    // Deactivation asks confirmation first.
    button(el, 'Desativar').click();
    fixture.detectChanges();
    expect(api['setServiceActive']).not.toHaveBeenCalled();
    expect(el.textContent).toContain('Desativar «Avaliação»? As marcações existentes mantêm-se');

    button(el, 'Confirmar desativação').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api['setServiceActive']).toHaveBeenCalledWith(activeService, false);

    // 412 error on reactivate displays stale version message inside #workspace-services with working reload.
    api['setServiceActive'].mockReturnValueOnce(
      throwError(() => new HttpErrorResponse({ status: 412 })),
    );
    api['servicesPage'].mockClear();
    button(el, 'Reativar').click();
    await fixture.whenStable();
    fixture.detectChanges();
    const servicesSection = el.querySelector('#workspace-services')!;
    expect(servicesSection.textContent).toContain('Este registo foi alterado por outra pessoa');
    button(servicesSection as HTMLElement, 'Atualizar serviços').click();
    await fixture.whenStable();
    expect(api['servicesPage']).toHaveBeenCalled();

    // Toggling active state of an open edited service refreshes its version (prevents self-inflicted 412).
    const editButtons = Array.from(servicesSection.querySelectorAll('button')).filter(
      (b) => b.textContent?.trim() === 'Editar',
    );
    (editButtons[0] as HTMLButtonElement).click();
    fixture.detectChanges();
    button(servicesSection as HTMLElement, 'Desativar').click();
    fixture.detectChanges();
    button(servicesSection as HTMLElement, 'Confirmar desativação').click();
    await fixture.whenStable();
    fixture.detectChanges();
    el.querySelector<HTMLFormElement>('#service-create-form form')!.dispatchEvent(
      new Event('submit'),
    );
    await fixture.whenStable();
    expect(api['updateService']).toHaveBeenCalledWith(
      expect.objectContaining({ id: 'svc-1', version: 4 }),
      expect.any(Object),
    );
  });

  it('cancela mutações de serviços quando a secção é destruída a meio do pedido', async () => {
    const pending = new Subject<typeof activeService>();
    api['setServiceActive'].mockReturnValueOnce(pending);
    const { fixture, el } = await render();
    api['servicesPage'].mockClear();

    button(el, 'Desativar').click();
    fixture.detectChanges();
    button(el, 'Confirmar desativação').click();
    fixture.destroy();
    await new Promise((resolve) => setTimeout(resolve));

    pending.next({ ...activeService, active: false, version: 4 });
    pending.complete();
    await new Promise((resolve) => setTimeout(resolve));

    expect(api['setServiceActive']).toHaveBeenCalledOnce();
    expect(api['servicesPage']).not.toHaveBeenCalled();
    expect(TestBed.inject(ToastService).toasts()).toEqual([]);
  });

  it('oculta tipos arquivados em novos serviços mas preserva o atual com etiqueta (arquivado)', async () => {
    const { fixture, el } = await render();

    // New service form hides archived type.
    button(el, 'Novo serviço').click();
    fixture.detectChanges();
    const newOptions = Array.from(
      el.querySelectorAll<HTMLOptionElement>('#service-type-select option'),
    ).map((o) => o.textContent?.trim());
    expect(newOptions).toContain('Fisioterapia');
    expect(newOptions.some((o) => o?.includes('Terapia antiga'))).toBe(false);

    // Editing service that already uses archived type keeps it labelled "(arquivado)".
    button(el, 'Editar').click();
    fixture.detectChanges();
    const editOptions = Array.from(
      el.querySelectorAll<HTMLOptionElement>('#service-type-select option'),
    ).map((o) => o.textContent?.trim());
    expect(editOptions).toContain('Terapia antiga (arquivado)');

    // Description is sent on update.
    const desc = el.querySelector<HTMLTextAreaElement>('textarea[formcontrolname="description"]')!;
    desc.value = 'Descrição atualizada';
    desc.dispatchEvent(new Event('input'));
    el.querySelector<HTMLFormElement>('#service-create-form form')!.dispatchEvent(
      new Event('submit'),
    );
    await fixture.whenStable();
    expect(api['updateService']).toHaveBeenCalledWith(
      activeService,
      expect.objectContaining({ description: 'Descrição atualizada' }),
    );

    // Archive and restore catalog types, refreshing editingType version when open.
    const editTypeBtns = Array.from(el.querySelectorAll('button')).filter(
      (b) => b.textContent?.trim() === 'Editar tipo',
    );
    (editTypeBtns[0] as HTMLButtonElement).click();
    fixture.detectChanges();
    button(el, 'Arquivar').click();
    await fixture.whenStable();
    expect(api['setCatalogTypeActive']).toHaveBeenCalledWith(activeType, false);
    const catalogTypesSection = fixture.debugElement.query(
      By.directive(SettingsCatalogTypesSection),
    ).componentInstance as SettingsCatalogTypesSection;
    expect(catalogTypesSection['editingType']()?.version).toBe(2);

    button(el, 'Restaurar').click();
    await fixture.whenStable();
    expect(api['setCatalogTypeActive']).toHaveBeenLastCalledWith(archivedType, true);
  });
});

describe('CX-118 e handover de configuração', () => {
  const svc1 = {
    id: 'svc-1',
    name: 'Consulta A',
    description: null,
    durationMinutes: 45,
    price: 50,
    active: true,
    version: 1,
    typeId: null,
    equipmentId: null,
  };
  const svc2 = {
    id: 'svc-2',
    name: 'Consulta B',
    description: null,
    durationMinutes: 30,
    price: 35,
    active: true,
    version: 1,
    typeId: null,
    equipmentId: null,
  };
  const laser = { id: 'laser', name: 'Laser 1', active: true, version: 1 };
  const catType = {
    id: 'type-1',
    kind: 'Service' as const,
    name: 'Sessão',
    active: true,
    version: 1,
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
      servicesPage: vi.fn(() => of(page([svc1, svc2]))),
      practitionersPage: vi.fn(() => of(page([]))),
      catalogTypes: vi.fn(() => of([catType])),
      equipment: vi.fn(() => of([laser])),
      saveEquipment: vi.fn(() => of({ ...laser, active: false, version: 2 })),
      setCatalogTypeActive: vi.fn(() => of({ ...catType, active: false, version: 2 })),
      createService: vi.fn(() => of(svc1)),
      updateService: vi.fn(() => of(svc1)),
      createPractitioner: vi.fn(() =>
        throwError(
          () =>
            new HttpErrorResponse({
              status: 409,
              headers: new HttpHeaders({ 'X-Correlation-Id': '0HM0000000001:00000007' }),
              error: { code: 'DomainRule', title: 'Já existe um profissional com este nome.' },
            }),
        ),
      ),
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
      capabilities: ['Team.Manage'],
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

  function button(root: HTMLElement, text: string): HTMLButtonElement {
    const found = Array.from(root.querySelectorAll('button')).find(
      (b) => b.textContent?.trim() === text,
    );
    if (!found) throw new Error(`Sem botão «${text}»`);
    return found as HTMLButtonElement;
  }

  it('CX-118: pede confirmação antes de descartar alterações de serviço ao editar outro ou iniciar novo', async () => {
    const { fixture, el } = await render();
    const servicesSection = el.querySelector<HTMLElement>('#workspace-services')!;
    const editButtons = Array.from(servicesSection.querySelectorAll('button')).filter(
      (b) => b.textContent?.trim() === 'Editar',
    );
    (editButtons[0] as HTMLButtonElement).click();
    fixture.detectChanges();

    const nameInput = servicesSection.querySelector<HTMLInputElement>(
      'input[formcontrolname="name"]',
    )!;
    nameInput.value = 'Consulta A alterada';
    nameInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    // Clicking Editar on another service must open a confirmation dialog instead of wiping edits.
    (editButtons[1] as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(el.querySelector('gf-dialog')).not.toBeNull();
    expect(nameInput.value).toBe('Consulta A alterada');

    // Keeping edits closes dialog and preserves input.
    button(el, 'Continuar a editar').click();
    fixture.detectChanges();
    expect(el.querySelector('gf-dialog')).toBeNull();
    expect(nameInput.value).toBe('Consulta A alterada');

    // Confirming discard switches to the second service.
    (editButtons[1] as HTMLButtonElement).click();
    fixture.detectChanges();
    button(el, 'Descartar alterações').click();
    fixture.detectChanges();
    expect(
      servicesSection.querySelector<HTMLInputElement>('input[formcontrolname="name"]')!.value,
    ).toBe('Consulta B');

    // Modifying and starting a new service (closing/opening) also asks confirmation.
    const editedB = servicesSection.querySelector<HTMLInputElement>(
      'input[formcontrolname="name"]',
    )!;
    editedB.value = 'Consulta B alterada';
    editedB.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    button(servicesSection, 'Cancelar').click();
    fixture.detectChanges();
    expect(el.querySelector('gf-dialog')).not.toBeNull();
    button(el, 'Descartar alterações').click();
    fixture.detectChanges();
    expect(servicesSection.querySelector('#service-create-form form')).toBeNull();
  });

  it('handover: mostra erro inline nos tipos, estado ocupado ao arquivar tipo e erro de profissional na secção', async () => {
    const { fixture, el } = await render();

    // 1. Machines panel in Settings is read-only and links to /equipamentos.
    const eqPanel = el.querySelector<HTMLElement>('#settings-panel-maquinas')!;
    expect(eqPanel.querySelector('a[href="/equipamentos"]')?.textContent?.trim()).toBe(
      'Gerir em Máquinas',
    );
    expect(eqPanel.querySelector('button')).toBeNull();

    // 2. Type form shows inline field error with aria-describedby when submitted empty.
    const typesPanel = el.querySelector<HTMLElement>('#settings-panel-tipos')!;
    button(typesPanel, 'Novo tipo').click();
    fixture.detectChanges();
    typesPanel.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    fixture.detectChanges();
    const typeInput = typesPanel.querySelector<HTMLInputElement>('input[formcontrolname="name"]')!;
    expect(typeInput.getAttribute('aria-invalid')).toBe('true');
    expect(typeInput.getAttribute('aria-describedby')).toBe('type-name-error');
    expect(typesPanel.querySelector('#type-name-error')?.textContent).toContain('nome');

    // 3. Archiving a type shows busy label while request is in flight.
    const pendingArchive = new Subject<unknown>();
    api['setCatalogTypeActive'].mockReturnValueOnce(pendingArchive);
    button(typesPanel, 'Arquivar').click();
    fixture.detectChanges();
    expect(typesPanel.textContent).toContain('A arquivar…');
    pendingArchive.next({ ...catType, active: false, version: 2 });
    pendingArchive.complete();
    await fixture.whenStable();
    fixture.detectChanges();

    // 4. New practitioner error appears inside #workspace-practitioners (not top-level error) with copy-reference action.
    const pracSection = el.querySelector<HTMLElement>('#workspace-practitioners')!;
    button(pracSection, 'Novo profissional').click();
    fixture.detectChanges();
    const pracName = pracSection.querySelector<HTMLInputElement>('input[formcontrolname="name"]')!;
    pracName.value = 'Ana Silva';
    pracName.dispatchEvent(new Event('input'));
    pracSection.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(pracSection.querySelector('gf-alert[tone="danger"]')?.textContent).toContain(
      'Já existe um profissional com este nome.',
    );
    expect(pracSection.querySelector('gf-error-reference button')?.textContent?.trim()).toBe(
      'Copiar referência',
    );
    expect(el.textContent).not.toContain('Atualizar gabinete');
  });
});

describe('Espaço de trabalho (separador gabinete)', () => {
  const original = {
    id: 'clinic',
    name: 'Gabinete',
    timeZone: 'Europe/Lisbon',
    ticketWidthMm: 80,
    version: 3,
  };
  const updated = {
    id: 'clinic',
    name: 'Gabinete do Chiado',
    timeZone: 'Europe/Paris',
    ticketWidthMm: 58,
    version: 4,
  };
  const empty = { items: [], page: 1, pageSize: 10, totalCount: 0, totalPages: 1 };
  const api = {
    workspace: vi.fn(() => of(original)),
    updateWorkspace: vi.fn(() => of(updated)),
    servicesPage: vi.fn(() => of(empty)),
    practitionersPage: vi.fn(() => of(empty)),
    catalogTypes: vi.fn(() => of([])),
    equipment: vi.fn(() => of([])),
  };
  type SettingsPage = {
    workspace: { (): typeof original | null };
    workspaceForm: {
      controls: {
        name: { setValue(value: string): void; markAsDirty(): void };
        timeZone: { setValue(value: string): void };
        ticketWidthMm: { setValue(value: number): void };
      };
      dirty: boolean;
    };
    savingWorkspace: { (): boolean };
    error: { (): string };
    errorRef: { (): string | null };
    workspaceNotice: { (): string };
    saveWorkspace(): Promise<void>;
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
      capabilities: [],
      activeModules: ['Core'],
    });
  });

  async function render() {
    const fixture = TestBed.createComponent(Settings);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return { fixture, component: fixture.componentInstance as unknown as SettingsPage };
  }

  function dirtyForm(component: SettingsPage) {
    component.workspaceForm.controls.name.setValue('Gabinete do Chiado');
    component.workspaceForm.controls.name.markAsDirty();
    component.workspaceForm.controls.timeZone.setValue('Europe/Paris');
    component.workspaceForm.controls.ticketWidthMm.setValue(58);
  }

  it('guarda o espaço de trabalho e atualiza o nome e o fuso na sessão', async () => {
    const { component } = await render();
    dirtyForm(component);
    await component.saveWorkspace();

    expect(api['updateWorkspace']).toHaveBeenCalledExactlyOnceWith(
      { name: 'Gabinete do Chiado', timeZone: 'Europe/Paris', ticketWidthMm: 58 },
      original,
    );
    expect(component.workspace()?.name).toBe('Gabinete do Chiado');
    expect(component.workspace()?.timeZone).toBe('Europe/Paris');
    const user = TestBed.inject(Session).user();
    expect(user?.clinicName).toBe('Gabinete do Chiado');
    expect(user?.timeZone).toBe('Europe/Paris');
    expect(component.workspaceNotice()).toBe('Espaço de trabalho guardado.');
    expect(component.error()).toBe('');
  });

  it.each([80.5, 20, 250])('rejeita ticketWidthMm=%s antes de chamar a API', async (width) => {
    const { component } = await render();
    dirtyForm(component);
    component.workspaceForm.controls.ticketWidthMm.setValue(width);
    await component.saveWorkspace();

    expect(api['updateWorkspace']).not.toHaveBeenCalled();
    expect(component.savingWorkspace()).toBe(false);
  });

  it('ignora envios duplicados enquanto uma gravação está em curso', async () => {
    const pendingSave = new Subject<typeof updated>();
    api['updateWorkspace'].mockReturnValueOnce(pendingSave);
    const { component } = await render();
    dirtyForm(component);

    const first = component.saveWorkspace();
    const second = component.saveWorkspace();
    await second;
    expect(api['updateWorkspace']).toHaveBeenCalledOnce();
    expect(component.savingWorkspace()).toBe(true);

    pendingSave.next(updated);
    pendingSave.complete();
    await first;
    expect(component.savingWorkspace()).toBe(false);
  });

  it.each([409, 412])(
    'mantém o formulário sujo quando a gravação falha com HTTP %s',
    async (status) => {
      api['updateWorkspace'].mockReturnValueOnce(
        throwError(() => new HttpErrorResponse({ status })),
      );
      const { component } = await render();
      dirtyForm(component);
      await component.saveWorkspace();

      expect(component.workspaceForm.dirty).toBe(true);
      expect(component.error()).not.toBe('');
      expect(component.workspace()?.name).toBe('Gabinete');
    },
  );

  it('não deixa uma gravação atrasada do gabinete A tocar nos dados do gabinete B', async () => {
    const pendingSave = new Subject<typeof updated>();
    api['updateWorkspace'].mockReturnValueOnce(pendingSave);
    const { component } = await render();
    dirtyForm(component);
    const saving = component.saveWorkspace();
    expect(api['updateWorkspace']).toHaveBeenCalledOnce();

    TestBed.inject(Session).user.set({
      id: 'user',
      name: 'Líder',
      roles: ['Admin'],
      clinicId: 'clinic-b',
      clinicName: 'Clínica B',
      timeZone: 'America/Sao_Paulo',
      capabilities: [],
      activeModules: ['Core'],
    });
    pendingSave.next(updated);
    pendingSave.complete();
    await saving;

    const user = TestBed.inject(Session).user();
    expect(user?.clinicId).toBe('clinic-b');
    expect(user?.clinicName).toBe('Clínica B');
    expect(user?.timeZone).toBe('America/Sao_Paulo');
    expect(component.workspace()?.name).toBe('Gabinete');
    expect(component.workspaceNotice()).toBe('');
    expect(component.error()).toBe('');
    expect(component.errorRef()).toBeNull();
  });

  it('não deixa um erro atrasado do gabinete A escrever no estado de erro do gabinete B', async () => {
    const pendingSave = new Subject<typeof updated>();
    api['updateWorkspace'].mockReturnValueOnce(pendingSave);
    const { component } = await render();
    dirtyForm(component);
    const saving = component.saveWorkspace();

    TestBed.inject(Session).user.set({
      id: 'user',
      name: 'Líder',
      roles: ['Admin'],
      clinicId: 'clinic-b',
      clinicName: 'Clínica B',
      timeZone: 'America/Sao_Paulo',
      capabilities: [],
      activeModules: ['Core'],
    });
    pendingSave.error(
      new HttpErrorResponse({
        status: 500,
        error: { code: 'ServerError', title: 'Falha interna.' },
      }),
    );
    await saving;

    const user = TestBed.inject(Session).user();
    expect(user?.clinicName).toBe('Clínica B');
    expect(user?.timeZone).toBe('America/Sao_Paulo');
    expect(component.error()).toBe('');
    expect(component.errorRef()).toBeNull();
    expect(component.workspaceNotice()).toBe('');
  });

  it('ignora uma gravação atrasada depois de A→B→A mesmo voltando ao mesmo gabinete', async () => {
    const pendingSave = new Subject<typeof updated>();
    api['updateWorkspace'].mockReturnValueOnce(pendingSave);
    const { component } = await render();
    dirtyForm(component);
    const session = TestBed.inject(Session);
    const switchClinic = (clinicId: string, clinicName: string, timeZone: string) => {
      session.selectEstablishment(clinicId);
      session.user.set({
        ...session.user()!,
        clinicId,
        clinicName,
        timeZone,
      });
    };

    const saving = component.saveWorkspace();
    expect(api['updateWorkspace']).toHaveBeenCalledOnce();

    switchClinic('clinic-b', 'Clínica B', 'America/Sao_Paulo');
    switchClinic('clinic', 'Gabinete', 'Europe/Lisbon');
    pendingSave.next(updated);
    pendingSave.complete();
    await saving;

    const user = session.user();
    expect(user?.clinicId).toBe('clinic');
    expect(user?.clinicName).toBe('Gabinete');
    expect(user?.timeZone).toBe('Europe/Lisbon');
    expect(component.workspace()?.name).toBe('Gabinete');
    expect(component.workspaceNotice()).toBe('');
    expect(component.error()).toBe('');
    expect(component.savingWorkspace()).toBe(false);
  });
});

describe('Mutações de configurações obsoletas após troca de contexto', () => {
  const catalogType: CatalogType = {
    id: 'type-1',
    kind: 'Service',
    name: 'Consulta',
    active: true,
    version: 1,
  };
  const emptyPage = { items: [], page: 1, pageSize: 10, totalCount: 0, totalPages: 1 };
  let api: Record<string, ReturnType<typeof vi.fn>>;

  beforeEach(() => {
    api = {
      saveCatalogType: vi.fn(() => of(catalogType)),
      createPractitioner: vi.fn(() =>
        of({ id: 'prac-1', name: 'Dra. Ana', active: true, version: 1 } as Practitioner),
      ),
      practitionersPage: vi.fn(() => of(emptyPage)),
    };
    TestBed.configureTestingModule({
      imports: [SettingsCatalogTypesSection, SettingsPractitionersSection],
      providers: [provideRouter([]), { provide: ClinicApi, useValue: api }],
    });
  });

  it('não emite nem mostra nada quando a gravação de um tipo resolve após troca de clínica', async () => {
    const pending = new Subject<CatalogType>();
    api['saveCatalogType'].mockReturnValueOnce(pending);
    const fixture = TestBed.createComponent(SettingsCatalogTypesSection);
    fixture.componentRef.setInput('types', [catalogType]);
    fixture.detectChanges();
    const section = fixture.componentInstance;
    const reloadRequested = vi.fn();
    const typeCreated = vi.fn();
    section.reloadRequested.subscribe(reloadRequested);
    section.typeCreated.subscribe(typeCreated);

    section['newType']();
    section['typeForm'].controls.name.setValue('Novo tipo');
    const saving = section['saveType']();
    TestBed.inject(Session).bumpContextEpoch();
    pending.next({ ...catalogType, id: 'type-2', name: 'Novo tipo' });
    pending.complete();
    await saving;
    await fixture.whenStable();

    expect(TestBed.inject(ToastService).toasts()).toEqual([]);
    expect(reloadRequested).not.toHaveBeenCalled();
    expect(typeCreated).not.toHaveBeenCalled();
    expect(section['notice']()).toBe('');
    expect(section['actionError']()).toBe('');
    fixture.destroy();
  });

  it('não emite toast nem erro quando a criação de profissional resolve após destruição', async () => {
    const pending = new Subject<Practitioner>();
    api['createPractitioner'].mockReturnValueOnce(pending);
    const fixture = TestBed.createComponent(SettingsPractitionersSection);
    fixture.componentRef.setInput('types', []);
    fixture.detectChanges();
    const section = fixture.componentInstance;
    const catalogTypeCreated = vi.fn();
    section.catalogTypeCreated.subscribe(catalogTypeCreated);

    section['practitionerForm'].controls.name.setValue('Dra. Ana');
    const saving = section['savePractitioner']();
    fixture.destroy();
    pending.next({ id: 'prac-1', name: 'Dra. Ana' } as Practitioner);
    pending.complete();
    await saving;

    expect(TestBed.inject(ToastService).toasts()).toEqual([]);
    expect(catalogTypeCreated).not.toHaveBeenCalled();
    expect(section['notice']()).toBe('');
    expect(section['practitionersError']()).toBe('');
  });
});
