import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { Observable, of, Subject, throwError } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { User } from '../../core/models';
import { confirmDraftDeparture } from '../../core/pos-draft.guard';
import { AvailabilityApi } from '../availability/availability-api';
import { OnlineBookingApi, OnlineBookingSettings, PublicProfile } from './online-booking-api';
import { OnlineBookingSettingsPage } from './online-booking-settings';

describe('Contrato HTTP da imagem de capa', () => {
  it('usa a versão no corpo do PUT e no If-Match da remoção', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const api = TestBed.inject(OnlineBookingApi);
    const http = TestBed.inject(HttpTestingController);
    const url = '/api/online-booking/cover-photo';

    api.coverPhoto().subscribe();
    http.expectOne({ method: 'GET', url }).flush({ pngBase64: null, version: 2 });

    api.saveCoverPhoto('AA==', 2).subscribe();
    const put = http.expectOne({ method: 'PUT', url });
    expect(put.request.body).toEqual({ pngBase64: 'AA==', version: 2 });
    put.flush({ pngBase64: 'AA==', version: 3 });

    api.deleteCoverPhoto(3).subscribe();
    const removal = http.expectOne({ method: 'DELETE', url });
    expect(removal.request.headers.get('If-Match')).toBe('"3"');
    removal.flush({ pngBase64: null, version: 4 });
    http.verify();
  });
});

const administrator: User = {
  id: 'admin-ficticio',
  name: 'Administrador Fictício',
  roles: ['Admin'],
  clinicId: 'clinic-a',
  clinicName: 'Gabinete A',
  timeZone: 'Europe/Lisbon',
  organizationId: 'org-a',
  organizationRole: 'Leader',
  capabilities: [],
};

describe('Preparar a marcação online', () => {
  const readiness = vi.fn();
  const saveSettings = vi.fn();
  const profile = vi.fn();
  const saveProfile = vi.fn();
  const news = vi.fn();
  const coverPhoto = vi.fn();
  const saveCoverPhoto = vi.fn();
  const deleteCoverPhoto = vi.fn();
  const photo = vi.fn();
  const equipmentPhoto = vi.fn();
  const defaultProfile: PublicProfile = {
    tagline: null,
    about: null,
    addressLine: null,
    postalCode: null,
    city: null,
    phone: null,
    email: null,
    openingHours: null,
    highlights: [],
    showServices: true,
    showTeam: true,
    showEquipment: false,
    showContacts: true,
    version: 0,
  };
  beforeEach(() => {
    vi.resetAllMocks();
    profile.mockReturnValue(of(defaultProfile));
    news.mockReturnValue(of([]));
    coverPhoto.mockReturnValue(of({ pngBase64: null, version: 0 }));
    photo.mockReturnValue(
      of({ practitionerId: 'ana', pngBase64: null, published: false, version: 0 }),
    );
    equipmentPhoto.mockReturnValue(
      of({ equipmentId: 'eq-1', pngBase64: null, published: false, version: 0 }),
    );
    TestBed.configureTestingModule({
      imports: [OnlineBookingSettingsPage],
      providers: [
        provideRouter([]),
        { provide: ClinicApi, useValue: { services: () => of([]), equipment: () => of([]) } },
        {
          provide: OnlineBookingApi,
          useValue: {
            readiness,
            saveSettings,
            profile,
            saveProfile,
            news,
            coverPhoto,
            saveCoverPhoto,
            deleteCoverPhoto,
            photo,
            equipmentPhoto,
            settings: () =>
              of({
                enabled: true,
                slug: 'teste',
                minNoticeHours: 0,
                maxDaysAhead: 30,
                serviceIds: [],
                intro: null,
                version: 1,
              }),
          },
        },
        {
          provide: AvailabilityApi,
          useValue: {
            get: () =>
              of({
                practitionerId: 'ana',
                timeZone: 'Europe/Lisbon',
                enforced: false,
                windows: [],
                closedDates: [],
                version: 0,
              }),
          },
        },
      ],
    });
  });

  async function openCoverEditor() {
    readiness.mockReturnValue(of({ bookablePractitioners: [], unavailablePractitioners: [] }));
    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    const render = async () => {
      await new Promise((resolve) => setTimeout(resolve, 0));
      fixture.detectChanges();
    };
    fixture.detectChanges();
    await render();
    const root = fixture.nativeElement as HTMLElement;
    root.querySelector<HTMLButtonElement>('#online-booking-tab-pagina-publica')!.click();
    await render();
    const editor = root.querySelector<HTMLElement>('gf-online-booking-cover-photo')!;
    const button = (label: string) =>
      Array.from(editor.querySelectorAll('button')).find((b) => b.textContent?.trim() === label)!;
    const preview = () => editor.querySelector('img')?.getAttribute('src');
    const chooseImage = async (width = 1600, height = 900) => {
      const input = editor.querySelector<HTMLInputElement>('input[type="file"]')!;
      Object.defineProperty(input, 'files', {
        value: [new File(['synthetic'], 'cover.png', { type: 'image/png' })],
      });
      vi.stubGlobal(
        'createImageBitmap',
        vi.fn().mockResolvedValue({ width, height, close: vi.fn() }),
      );
      const context = vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({
        drawImage: vi.fn(),
      } as unknown as CanvasRenderingContext2D);
      const encode = vi
        .spyOn(HTMLCanvasElement.prototype, 'toDataURL')
        .mockReturnValue('data:image/png;base64,AQ==');
      try {
        input.dispatchEvent(new Event('change'));
        await render();
      } finally {
        vi.unstubAllGlobals();
        context.mockRestore();
        encode.mockRestore();
      }
    };
    return { editor, button, preview, chooseImage, render };
  }

  it('carrega a imagem de capa fora do formulário do perfil', async () => {
    coverPhoto.mockReturnValue(of({ pngBase64: 'AA==', version: 3 }));
    const { editor, button, preview } = await openCoverEditor();
    expect(editor.closest('form')).toBeNull();
    expect(coverPhoto).toHaveBeenCalled();
    expect(preview()).toBe('data:image/png;base64,AA==');
    expect(button('Guardar imagem de capa').disabled).toBe(true);
  });

  it('prepara e guarda uma nova capa com a sua própria versão', async () => {
    saveCoverPhoto.mockReturnValue(of({ pngBase64: 'AQ==', version: 1 }));
    const { button, preview, chooseImage, render } = await openCoverEditor();
    await chooseImage();
    expect(preview()).toBe('data:image/png;base64,AQ==');
    expect(saveCoverPhoto).not.toHaveBeenCalled();
    button('Guardar imagem de capa').click();
    await render();
    expect(saveCoverPhoto).toHaveBeenCalledExactlyOnceWith('AQ==', 0);
    expect(saveProfile).not.toHaveBeenCalled();
    expect(button('Guardar imagem de capa').disabled).toBe(true);
  });

  it('só elimina uma capa carregada depois de guardar a remoção', async () => {
    coverPhoto.mockReturnValue(of({ pngBase64: 'AA==', version: 3 }));
    deleteCoverPhoto.mockReturnValue(of({ pngBase64: null, version: 4 }));
    const { button, preview, render } = await openCoverEditor();
    button('Remover imagem de capa').click();
    await render();
    expect(preview()).toBeUndefined();
    expect(deleteCoverPhoto).not.toHaveBeenCalled();
    button('Guardar imagem de capa').click();
    await render();
    expect(deleteCoverPhoto).toHaveBeenCalledExactlyOnceWith(3);
    expect(button('Guardar imagem de capa').disabled).toBe(true);
  });

  it('avisa que a remoção da capa só é aplicada ao guardar', async () => {
    coverPhoto.mockReturnValue(of({ pngBase64: 'AA==', version: 3 }));
    deleteCoverPhoto.mockReturnValue(of({ pngBase64: null, version: 4 }));
    const { editor, button, render } = await openCoverEditor();
    const note = 'A imagem atual será removida ao guardar.';
    expect(editor.textContent).not.toContain(note);

    button('Remover imagem de capa').click();
    await render();
    expect(editor.textContent).toContain(note);
    expect(deleteCoverPhoto).not.toHaveBeenCalled();

    button('Guardar imagem de capa').click();
    await render();
    expect(deleteCoverPhoto).toHaveBeenCalledExactlyOnceWith(3);
    expect(editor.textContent).not.toContain(note);
  });

  it('mantém a imagem escolhida após um 412 e grava só depois de atualizar a versão', async () => {
    coverPhoto
      .mockReturnValueOnce(of({ pngBase64: 'AA==', version: 3 }))
      .mockReturnValueOnce(of({ pngBase64: 'Ag==', version: 4 }));
    saveCoverPhoto
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 412 })))
      .mockReturnValueOnce(of({ pngBase64: 'AQ==', version: 5 }));
    const { button, preview, chooseImage, render } = await openCoverEditor();
    await chooseImage();
    button('Guardar imagem de capa').click();
    await render();
    expect(button('Guardar imagem de capa').disabled).toBe(true);
    expect(preview()).toBe('data:image/png;base64,AQ==');
    button('Atualizar versão e manter alteração').click();
    await render();
    expect(preview()).toBe('data:image/png;base64,AQ==');
    expect(saveCoverPhoto).toHaveBeenCalledExactlyOnceWith('AQ==', 3);
    button('Guardar imagem de capa').click();
    await render();
    expect(saveCoverPhoto).toHaveBeenLastCalledWith('AQ==', 4);
  });
  it('impede ativação sem disponibilidade e permite configurar o funcionário no próprio ecrã', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [], unavailablePractitioners: [{ id: 'ana', name: 'Ana' }] }),
    );
    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('A página não tem profissionais disponíveis');
    const save = root.querySelector('button[type="submit"]') as HTMLButtonElement;
    expect(save.disabled).toBe(true);
    const configure = Array.from(root.querySelectorAll('button')).find((button) =>
      button.textContent?.includes('Configurar disponibilidade'),
    )!;
    configure.click();
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(root.textContent).toContain('Horário de Ana');
    expect(root.querySelector('form form')).toBeNull();
    expect(saveSettings).not.toHaveBeenCalled();
    fixture.destroy();
  });
  it('pré-visualiza a mensagem da marcação e a frase da página pública nos seus destinos', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    const enter = (field: string, value: string) => {
      const control = root.querySelector<HTMLInputElement | HTMLTextAreaElement>(
        `[aria-describedby="booking-${field}-help"]`,
      )!;
      control.value = value;
      control.dispatchEvent(new Event('input'));
      fixture.detectChanges();
    };
    const booking = root.querySelector('figure[aria-labelledby="booking-intro-preview"]')!;
    const home = root.querySelector('figure[aria-labelledby="booking-tagline-preview"]')!;
    enter('intro', 'Escolha a sua marcação');
    enter('tagline', 'Fisioterapia e reabilitação');

    expect(booking.textContent).toContain('Escolha a sua marcação');
    expect(booking.textContent).not.toContain('Fisioterapia e reabilitação');
    expect(home.textContent).toContain('Fisioterapia e reabilitação');
    expect(home.textContent).not.toContain('Escolha a sua marcação');

    saveSettings.mockReturnValue(
      of({ slug: 'teste', enabled: true, version: 2, intro: '  Fisioterapia e reabilitação  ' }),
    );
    root
      .querySelector<HTMLTextAreaElement>('textarea[aria-describedby="booking-intro-help"]')!
      .form!.dispatchEvent(new Event('submit'));
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(home.querySelectorAll('p')).toHaveLength(2);

    saveSettings.mockReturnValue(
      of({ slug: 'teste', enabled: true, version: 3, intro: '  Escolha a sua marcação  ' }),
    );
    root
      .querySelector<HTMLTextAreaElement>('textarea[aria-describedby="booking-intro-help"]')!
      .form!.dispatchEvent(new Event('submit'));
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(home.textContent).toContain('Escolha a sua marcação');
    expect(saveProfile).not.toHaveBeenCalled();
    fixture.destroy();
  });

  it('permite guardar quando a equipa tem horário publicado', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(
      (fixture.nativeElement.querySelector('button[type="submit"]') as HTMLButtonElement).disabled,
    ).toBe(false);
    expect(fixture.nativeElement.textContent).toContain('1 profissional(is)');
    fixture.destroy();
  });

  it('navega entre separadores com setas, Home e End, movendo a seleção e o foco', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    const tab = (id: string) =>
      root.querySelector<HTMLButtonElement>(`#online-booking-tab-${id}`)!;
    const activeTabId = () => {
      const selected = root.querySelector('[role="tab"][aria-selected="true"]');
      return selected?.id.replace('online-booking-tab-', '');
    };
    const press = async (id: string, keyName: string) => {
      tab(id).dispatchEvent(new KeyboardEvent('keydown', { key: keyName, bubbles: true }));
      await new Promise((resolve) => setTimeout(resolve, 0));
      fixture.detectChanges();
    };

    await press('marcacao', 'ArrowRight');
    expect(activeTabId()).toBe('servicos-equipa');
    expect(document.activeElement).toBe(tab('servicos-equipa'));

    await press('servicos-equipa', 'End');
    expect(activeTabId()).toBe('novidades');
    expect(document.activeElement).toBe(tab('novidades'));

    await press('novidades', 'ArrowRight');
    expect(activeTabId()).toBe('marcacao');
    expect(document.activeElement).toBe(tab('marcacao'));

    await press('marcacao', 'ArrowLeft');
    expect(activeTabId()).toBe('novidades');
    expect(document.activeElement).toBe(tab('novidades'));

    await press('novidades', 'Home');
    expect(activeTabId()).toBe('marcacao');
    expect(document.activeElement).toBe(tab('marcacao'));
    fixture.destroy();
  });

  it('mantém a gravação ativa ao carregar a equipa e oferece nova tentativa quando falha', async () => {
    const pending = new Subject<never>();
    readiness.mockReturnValueOnce(pending).mockReturnValue(
      of({
        bookablePractitioners: [{ id: 'ana', name: 'Ana' }],
        unavailablePractitioners: [],
      }),
    );
    saveSettings.mockReturnValue(of({ slug: 'teste', enabled: true, version: 2 }));
    const fixture = await openSettings();
    const root = fixture.nativeElement as HTMLElement;
    const button = (label: string) =>
      Array.from(root.querySelectorAll('button')).find(
        (item) => item.textContent?.trim() === label && !item.closest('[hidden]'),
      )!;
    const save = () => root.querySelector<HTMLButtonElement>('button[type="submit"]')!;
    expect(save().disabled).toBe(false);
    expect(root.textContent).toContain('A carregar a equipa e os horários.');
    expect(root.textContent).not.toContain('Não foi possível verificar a equipa');
    expect(root.textContent).not.toContain('Para ativar a marcação online, configure primeiro');

    pending.error(new Error('Rede indisponível'));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(save().disabled).toBe(false);
    expect(root.textContent).toContain('Não foi possível verificar a equipa');
    save().click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(saveSettings).toHaveBeenCalledWith(expect.objectContaining({ enabled: true }));

    root.querySelector<HTMLButtonElement>('#online-booking-tab-servicos-equipa')!.click();
    await fixture.whenStable();
    fixture.detectChanges();
    button('Tentar novamente').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(root.textContent).toContain('1 profissional(is)');
    fixture.destroy();
  });

  it('explica a confirmação do email e indica Serviços e equipa nas regras', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const fixture = await openSettings();
    const rules = (fixture.nativeElement as HTMLElement).querySelector(
      'gf-online-booking-rules-tab',
    )!;
    expect(rules.textContent).toMatch(
      /confirma o email através de um link de acesso antes de enviar o pedido/,
    );
    expect(rules.textContent).toContain('O pedido não gera SMS.');
    expect(rules.textContent).toContain('«Serviços e equipa»');
    fixture.destroy();
  });

  it('guarda o aviso público sem mostrar alerta de pré-ficha quando está desligada', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const privacyNotice = 'Responsável: Gabinete de teste.';
    saveSettings.mockReturnValue(of({ privacyNotice, version: 2, slug: 'teste', enabled: true }));
    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).not.toContain(
      'A pré-ficha clínica só pode ser ativada com um aviso de privacidade',
    );
    const field = root.querySelector(
      'textarea[formcontrolname="privacyNotice"]',
    ) as HTMLTextAreaElement;
    field.value = privacyNotice;
    field.dispatchEvent(new Event('input'));
    root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(saveSettings).toHaveBeenCalledWith(
      expect.objectContaining({ privacyNotice, version: 1 }),
    );
    expect(root.textContent).not.toContain(
      'A pré-ficha clínica só pode ser ativada com um aviso de privacidade',
    );
    fixture.destroy();
  });

  it('bloqueia a pré-ficha sem aviso de privacidade e envia a escolha no save', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const api = TestBed.inject(OnlineBookingApi) as unknown as {
      settings: ReturnType<typeof vi.fn>;
    };
    api.settings = vi.fn().mockReturnValue(
      of({
        enabled: true,
        slug: 'teste',
        minNoticeHours: 0,
        maxDaysAhead: 30,
        serviceIds: [],
        intro: null,
        privacyNotice: null,
        preIntakeEnabled: false,
        version: 1,
      }),
    );
    saveSettings.mockReturnValue(
      of({
        slug: 'teste',
        enabled: true,
        version: 2,
        privacyNotice: 'Responsável: Gabinete de teste.',
        preIntakeEnabled: true,
      }),
    );
    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    const checkbox = root.querySelector<HTMLInputElement>(
      'input[formcontrolname="preIntakeEnabled"]',
    )!;
    expect(checkbox.disabled).toBe(true);
    expect(root.textContent).not.toContain(
      'A pré-ficha clínica só pode ser ativada com um aviso de privacidade',
    );

    const notice = root.querySelector<HTMLTextAreaElement>(
      'textarea[formcontrolname="privacyNotice"]',
    )!;
    notice.value = 'Responsável: Gabinete de teste.';
    notice.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(checkbox.disabled).toBe(false);
    expect(root.textContent).not.toContain(
      'A pré-ficha clínica só pode ser ativada com um aviso de privacidade',
    );

    checkbox.click();
    fixture.detectChanges();
    expect(checkbox.checked).toBe(true);

    // Apagar o aviso desativa e desmarca a pré-ficha até haver novo texto.
    notice.value = '';
    notice.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(checkbox.disabled).toBe(true);
    expect(checkbox.checked).toBe(false);

    notice.value = 'Responsável: Gabinete de teste.';
    notice.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    checkbox.click();
    fixture.detectChanges();
    expect(checkbox.checked).toBe(true);

    root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(saveSettings).toHaveBeenCalledWith(
      expect.objectContaining({
        privacyNotice: 'Responsável: Gabinete de teste.',
        preIntakeEnabled: true,
        version: 1,
      }),
    );
    expect(fixture.componentInstance['form'].controls.preIntakeEnabled.value).toBe(true);
    fixture.destroy();
  });

  it('mantém a ativação e a privacidade editadas enquanto guarda as regras', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const pending = new Subject<OnlineBookingSettings>();
    saveSettings.mockReturnValueOnce(pending);
    const fixture = await openSettings();
    const component = fixture.componentInstance;
    const root = fixture.nativeElement as HTMLElement;
    const enabled = root.querySelector<HTMLInputElement>('input[formcontrolname="enabled"]')!;
    const privacy = root.querySelector<HTMLTextAreaElement>(
      'textarea[formcontrolname="privacyNotice"]',
    )!;
    const preIntake = root.querySelector<HTMLInputElement>(
      'input[formcontrolname="preIntakeEnabled"]',
    )!;

    enabled.click();
    const saving = component['performSettingsSave']();
    const submitted = saveSettings.mock.calls[0][0] as OnlineBookingSettings;
    expect(submitted).toMatchObject({ enabled: false, preIntakeEnabled: false, version: 1 });
    fixture.detectChanges();

    enabled.click();
    privacy.value = 'Aviso atualizado.';
    privacy.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    preIntake.click();
    pending.next({ ...submitted, version: 2 });
    await saving;
    fixture.detectChanges();

    const draft = { enabled: true, privacyNotice: 'Aviso atualizado.', preIntakeEnabled: true };
    expect(component['form'].getRawValue()).toMatchObject(draft);
    expect(component['form'].dirty).toBe(true);
    expect(component.hasUnsavedChanges()).toBe(true);
    expect(component['notice']()).toContain('alterações mais recentes por guardar');
    expect(component['publicUrl']()).toBeNull();
    expect(component['saving']()).toBe(false);

    saveSettings.mockReturnValueOnce(of({ ...submitted, ...draft, version: 3 }));
    await component['performSettingsSave']();
    expect(saveSettings).toHaveBeenLastCalledWith(
      expect.objectContaining({ ...draft, version: 2 }),
    );
    expect(component.hasUnsavedChanges()).toBe(false);
    fixture.destroy();
  });

  it('mantém os serviços selecionados enquanto guarda as regras', async () => {
    const pending = new Subject<OnlineBookingSettings>();
    saveSettings.mockReturnValueOnce(pending);
    const fixture = await openSettings();
    const component = fixture.componentInstance;

    component['toggle']('consulta');
    const saving = component['performSettingsSave']();
    const submitted = saveSettings.mock.calls[0][0] as OnlineBookingSettings;
    expect(submitted.serviceIds).toEqual(['consulta']);
    component['toggle']('avaliação');
    pending.next({ ...submitted, version: 2 });
    await saving;

    const serviceIds = ['consulta', 'avaliação'];
    expect(component['selected']()).toEqual(new Set(serviceIds));
    expect(component['form'].dirty).toBe(true);
    expect(component['notice']()).toContain('alterações mais recentes por guardar');
    expect(component.hasUnsavedChanges()).toBe(true);

    saveSettings.mockReturnValueOnce(of({ ...submitted, serviceIds, version: 3 }));
    await component['performSettingsSave']();
    expect(saveSettings).toHaveBeenLastCalledWith(
      expect.objectContaining({ serviceIds, version: 2 }),
    );
    expect(component.hasUnsavedChanges()).toBe(false);
    fixture.destroy();
  });

  it('ignora a resposta de guardar regras anterior ao recarregamento', async () => {
    const pending = new Subject<OnlineBookingSettings>();
    saveSettings.mockReturnValueOnce(pending);
    const fixture = await openSettings();
    const component = fixture.componentInstance;
    component['toggle']('consulta');
    const saving = component['performSettingsSave']();
    const submitted = saveSettings.mock.calls[0][0] as OnlineBookingSettings;
    vi.spyOn(TestBed.inject(OnlineBookingApi), 'settings').mockReturnValueOnce(
      of({ ...submitted, serviceIds: [], version: 3 }),
    );

    await component['loadSettingsAndServices']();
    pending.next({ ...submitted, version: 2 });
    await saving;

    expect(component['version']).toBe(3);
    expect(component['selected']().size).toBe(0);
    expect(component.hasUnsavedChanges()).toBe(false);
    expect(component['notice']()).toBeNull();
    expect(component['saving']()).toBe(false);
    fixture.destroy();
  });

  it('sincroniza preIntakeEnabled com a resposta do save', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const api = TestBed.inject(OnlineBookingApi) as unknown as {
      settings: ReturnType<typeof vi.fn>;
    };
    api.settings = vi.fn().mockReturnValue(
      of({
        enabled: true,
        slug: 'teste',
        minNoticeHours: 0,
        maxDaysAhead: 30,
        serviceIds: [],
        intro: null,
        privacyNotice: 'Aviso já guardado.',
        preIntakeEnabled: true,
        version: 3,
      }),
    );
    saveSettings.mockReturnValue(
      of({
        slug: 'teste',
        enabled: true,
        version: 4,
        privacyNotice: 'Aviso já guardado.',
        preIntakeEnabled: false,
      }),
    );
    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    const checkbox = root.querySelector<HTMLInputElement>(
      'input[formcontrolname="preIntakeEnabled"]',
    )!;
    expect(checkbox.disabled).toBe(false);
    expect(checkbox.checked).toBe(true);

    checkbox.click();
    fixture.detectChanges();
    root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(saveSettings).toHaveBeenCalledWith(
      expect.objectContaining({ preIntakeEnabled: false, version: 3 }),
    );
    expect(fixture.componentInstance['form'].controls.preIntakeEnabled.value).toBe(false);
    fixture.destroy();
  });

  it('mostra link Ver página pública, gere destaques até 6 e guarda o perfil público', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const savedProfile: PublicProfile = {
      ...defaultProfile,
      tagline: 'Fisioterapia clínica',
      about: 'Equipa experiente.',
      phone: '+351 210 000 000',
      email: 'exemplo@exemplo.pt',
      highlights: [
        'Destaque 1',
        'Destaque 2',
        'Destaque 3',
        'Destaque 4',
        'Destaque 5',
        'Destaque 6',
      ],
      showEquipment: true,
      version: 1,
    };
    saveProfile.mockReturnValue(of(savedProfile));
    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    const publicHomeLink = root.querySelector<HTMLAnchorElement>('a[href="/g/teste"]');
    expect(publicHomeLink?.textContent).toContain('Ver página pública');

    const tagline = root.querySelector<HTMLInputElement>('input[formcontrolname="tagline"]')!;
    tagline.value = 'Fisioterapia clínica';
    tagline.dispatchEvent(new Event('input'));

    const about = root.querySelector<HTMLTextAreaElement>('textarea[formcontrolname="about"]')!;
    about.value = 'Equipa experiente.';
    about.dispatchEvent(new Event('input'));

    const phone = root.querySelector<HTMLInputElement>('input[formcontrolname="phone"]')!;
    phone.value = '+351 210 000 000';
    phone.dispatchEvent(new Event('input'));

    const email = root.querySelector<HTMLInputElement>('input[formcontrolname="email"]')!;
    email.value = 'exemplo@exemplo.pt';
    email.dispatchEvent(new Event('input'));

    const showEquipment = root.querySelector<HTMLInputElement>(
      'input[formcontrolname="showEquipment"]',
    )!;
    showEquipment.click();

    const showPrices = root.querySelector<HTMLInputElement>('input[formcontrolname="showPrices"]')!;
    expect(showPrices.checked).toBe(false);
    showPrices.click();

    const highlightInput = root.querySelector<HTMLInputElement>(
      'input[aria-label="Novo destaque"]',
    )!;
    const addBtn = () =>
      Array.from(root.querySelectorAll('button')).find((b) =>
        b.textContent?.includes('Adicionar destaque'),
      ) as HTMLButtonElement;
    for (let i = 1; i <= 6; i++) {
      highlightInput.value = `Destaque ${i}`;
      highlightInput.dispatchEvent(new Event('input'));
      fixture.detectChanges();
      addBtn().click();
      fixture.detectChanges();
    }
    expect(root.textContent).toContain('6 / 6');
    expect(addBtn().disabled).toBe(true);

    const forms = root.querySelectorAll('form');
    forms[1].dispatchEvent(new Event('submit', { cancelable: true }));
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    expect(saveProfile).toHaveBeenCalledWith(
      expect.objectContaining({
        tagline: 'Fisioterapia clínica',
        about: 'Equipa experiente.',
        phone: '+351 210 000 000',
        email: 'exemplo@exemplo.pt',
        showEquipment: true,
        showPrices: true,
        highlights: [
          'Destaque 1',
          'Destaque 2',
          'Destaque 3',
          'Destaque 4',
          'Destaque 5',
          'Destaque 6',
        ],
        version: 0,
      }),
    );
    expect(root.textContent).toContain('Página pública guardada.');
    fixture.destroy();
  });

  it('trata conflito 412 e erro 400 ao guardar o perfil público', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    saveProfile.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 412 })));
    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    const profileForm = root.querySelectorAll('form')[1];
    profileForm.dispatchEvent(new Event('submit', { cancelable: true }));
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    expect(root.textContent).toContain('Este registo foi alterado por outra pessoa');
    const reloadBtn = Array.from(root.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Atualizar dados da página pública'),
    );
    expect(reloadBtn).toBeDefined();

    saveProfile.mockReturnValueOnce(
      throwError(
        () =>
          new HttpErrorResponse({
            status: 400,
            error: { code: 'InvalidPhone', title: 'Número de telefone inválido.' },
          }),
      ),
    );
    profileForm.dispatchEvent(new Event('submit', { cancelable: true }));
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    expect(root.textContent).toContain('Número de telefone inválido.');
    fixture.destroy();
  });

  it('mostra erro com Tentar novamente em vez de formulário vazio quando o perfil público falha ao carregar', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    profile
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(of({ ...defaultProfile, tagline: 'Carregado', version: 2 }));

    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    const section = root.querySelector('section[aria-labelledby="public-profile-title"]')!;
    expect(section.querySelector('form')).toBeNull();
    expect(section.textContent).toContain('indisponível');

    const retryBtn = Array.from(section.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Tentar novamente'),
    )!;
    expect(retryBtn).toBeDefined();
    retryBtn.click();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    expect(section.querySelector('form')).not.toBeNull();
    expect(section.querySelector<HTMLInputElement>('input[formcontrolname="tagline"]')?.value).toBe(
      'Carregado',
    );
    fixture.destroy();
  });

  it('rejeita telefone sem algarismos e adiciona automaticamente um destaque por guardar ao submeter', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    saveProfile.mockReturnValue(
      of({ ...defaultProfile, highlights: ['Destaque rascunho'], version: 1 }),
    );

    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    const phone = root.querySelector<HTMLInputElement>('input[formcontrolname="phone"]')!;
    phone.value = '---';
    phone.dispatchEvent(new Event('input'));
    phone.dispatchEvent(new Event('blur'));
    fixture.detectChanges();

    const forms = root.querySelectorAll('form');
    forms[1].dispatchEvent(new Event('submit', { cancelable: true }));
    fixture.detectChanges();
    expect(saveProfile).not.toHaveBeenCalled();
    expect(root.textContent).toContain('Indique pelo menos um algarismo');

    // Clear invalid phone, type an unsaved highlight draft, and submit directly.
    phone.value = '';
    phone.dispatchEvent(new Event('input'));
    const hlInput = root.querySelector<HTMLInputElement>('input[aria-label="Novo destaque"]')!;
    hlInput.value = 'Destaque rascunho';
    hlInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    forms[1].dispatchEvent(new Event('submit', { cancelable: true }));
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    expect(saveProfile).toHaveBeenCalledWith(
      expect.objectContaining({ highlights: ['Destaque rascunho'] }),
    );
    expect(hlInput.value).toBe('');
    fixture.destroy();
  });

  it('bloqueia a gravação com aviso se já houver 6 destaques e texto por adicionar', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    profile.mockReturnValue(
      of({
        ...defaultProfile,
        highlights: ['D1', 'D2', 'D3', 'D4', 'D5', 'D6'],
        version: 1,
      }),
    );

    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    fixture.componentInstance['onHighlightInput']('Sétimo destaque');
    fixture.detectChanges();

    const forms = root.querySelectorAll('form');
    forms[1].dispatchEvent(new Event('submit', { cancelable: true }));
    fixture.detectChanges();

    expect(saveProfile).not.toHaveBeenCalled();
    expect(root.textContent).toContain('Já atingiu o limite de 6 destaques');
    fixture.destroy();
  });

  it('oferece Atualizar dados após 412 ao guardar definições de marcação online e recarrega a versão', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const api = TestBed.inject(OnlineBookingApi) as unknown as {
      settings: ReturnType<typeof vi.fn>;
    };
    api.settings = vi
      .fn()
      .mockReturnValueOnce(
        of({
          enabled: true,
          slug: 'teste',
          minNoticeHours: 0,
          maxDaysAhead: 30,
          serviceIds: [],
          intro: null,
          version: 1,
        }),
      )
      .mockReturnValueOnce(
        of({
          enabled: true,
          slug: 'teste',
          minNoticeHours: 0,
          maxDaysAhead: 30,
          serviceIds: [],
          intro: null,
          version: 4,
        }),
      );
    saveSettings
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 412 })))
      .mockReturnValueOnce(of({ privacyNotice: '', version: 5, slug: 'teste', enabled: true }));

    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    const settingsForm = root.querySelectorAll('form')[0];
    settingsForm.dispatchEvent(new Event('submit', { cancelable: true }));
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    expect(root.textContent).toContain('Este registo foi alterado por outra pessoa');
    const reloadBtn = Array.from(root.querySelectorAll('button')).find(
      (b) => b.textContent?.trim() === 'Atualizar dados',
    )!;
    expect(reloadBtn).toBeDefined();
    reloadBtn.click();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    settingsForm.dispatchEvent(new Event('submit', { cancelable: true }));
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(saveSettings).toHaveBeenLastCalledWith(expect.objectContaining({ version: 4 }));
    fixture.destroy();
  });

  it('omite pagePublished em modo automático, envia true/false explícito e atualiza o link da página pública', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const api = TestBed.inject(OnlineBookingApi) as unknown as {
      settings: ReturnType<typeof vi.fn>;
    };
    api.settings = vi.fn().mockReturnValue(
      of({
        enabled: false,
        slug: 'teste',
        minNoticeHours: 0,
        maxDaysAhead: 30,
        serviceIds: [],
        intro: null,
        version: 1,
      }),
    );
    profile.mockReturnValue(
      of({ ...defaultProfile, highlights: ['Estacionamento'], pagePublished: null, version: 2 }),
    );
    saveProfile
      .mockReturnValueOnce(
        of({ ...defaultProfile, highlights: ['Estacionamento'], pagePublished: null, version: 3 }),
      )
      .mockReturnValueOnce(
        of({ ...defaultProfile, highlights: ['Estacionamento'], pagePublished: true, version: 4 }),
      )
      .mockReturnValueOnce(
        of({ ...defaultProfile, highlights: ['Estacionamento'], pagePublished: false, version: 5 }),
      );

    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    // Bookings disabled + legacy null pagePublished -> no public home link anywhere.
    const statusHomeLink = () =>
      Array.from(root.querySelectorAll<HTMLAnchorElement>('a[href="/g/teste"]')).find((a) =>
        a.textContent?.includes('Ver página pública'),
      );
    expect(statusHomeLink()).toBeUndefined();
    expect(root.querySelector('gf-online-booking-quality-card a[href="/g/teste"]')).toBeNull();
    expect(root.querySelector('gf-online-booking-quality-card')?.textContent).toContain(
      'Pré-visualização disponível após publicação.',
    );

    // Save without changing publication mode -> omits pagePublished and preserves highlights.
    const profileForm = root.querySelectorAll('form')[1];
    profileForm.dispatchEvent(new Event('submit', { cancelable: true }));
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const firstPayload = saveProfile.mock.calls[0][0] as Record<string, unknown>;
    expect('pagePublished' in firstPayload).toBe(false);
    expect(firstPayload['highlights']).toEqual(['Estacionamento']);

    // Explicitly publish page even while bookings are paused: quality confirmation first.
    const publishedRadio = root.querySelector<HTMLInputElement>(
      'input[formcontrolname="pagePublishedMode"][value="published"]',
    )!;
    publishedRadio.click();
    fixture.detectChanges();
    profileForm.dispatchEvent(new Event('submit', { cancelable: true }));
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    expect(saveProfile).toHaveBeenCalledTimes(1);
    expect(root.textContent).toContain('A página vai ficar visível com estes pontos em falta');
    const publishAnyway = Array.from(root.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Publicar mesmo assim'),
    )!;
    publishAnyway.click();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    expect(saveProfile).toHaveBeenLastCalledWith(
      expect.objectContaining({ pagePublished: true, highlights: ['Estacionamento'], version: 3 }),
    );
    expect(statusHomeLink()).toBeDefined();

    // Explicitly hide page.
    const hiddenRadio = root.querySelector<HTMLInputElement>(
      'input[formcontrolname="pagePublishedMode"][value="hidden"]',
    )!;
    hiddenRadio.click();
    fixture.detectChanges();
    profileForm.dispatchEvent(new Event('submit', { cancelable: true }));
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    expect(saveProfile).toHaveBeenLastCalledWith(
      expect.objectContaining({ pagePublished: false, version: 4 }),
    );
    expect(statusHomeLink()).toBeUndefined();
    fixture.destroy();
  });

  it('mantém a publicação editada enquanto guarda o perfil e usa a nova versão ao guardar de novo', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const pending = new Subject<PublicProfile>();
    saveProfile.mockReturnValueOnce(pending);
    const fixture = await openSettings();
    const component = fixture.componentInstance;
    const root = fixture.nativeElement as HTMLElement;
    const choose = (mode: 'hidden' | 'published') =>
      root
        .querySelector<HTMLInputElement>(
          `input[formcontrolname="pagePublishedMode"][value="${mode}"]`,
        )!
        .click();

    choose('hidden');
    const saving = component['performProfileSave']();
    expect(saveProfile).toHaveBeenCalledWith(
      expect.objectContaining({ pagePublished: false, version: 0 }),
    );
    fixture.detectChanges();

    choose('published');
    pending.next({ ...defaultProfile, pagePublished: false, version: 1 });
    await saving;
    fixture.detectChanges();

    expect(component['profileForm'].controls.pagePublishedMode.value).toBe('published');
    expect(component['profileForm'].dirty).toBe(true);
    expect(component.hasUnsavedChanges()).toBe(true);
    expect(component['profileNotice']()).toContain('alterações mais recentes por guardar');
    expect(component['publicHomeUrl']()).toBeNull();
    expect(component['profileSaving']()).toBe(false);

    saveProfile.mockReturnValueOnce(of({ ...defaultProfile, pagePublished: true, version: 2 }));
    await component['performProfileSave']();
    expect(saveProfile).toHaveBeenLastCalledWith(
      expect.objectContaining({ pagePublished: true, version: 1 }),
    );
    expect(component.hasUnsavedChanges()).toBe(false);
    fixture.destroy();
  });

  it.each([
    { action: 'escrever', highlights: ['Estacionamento'], draft: 'Elevador' },
    { action: 'adicionar', highlights: ['Estacionamento', 'Elevador'], draft: '' },
    { action: 'remover', highlights: [], draft: '' },
  ])(
    'preserva a edição ao $action um destaque enquanto guarda o perfil',
    async ({ action, highlights, draft }) => {
      const original = { ...defaultProfile, highlights: ['Estacionamento'] };
      profile.mockReturnValueOnce(of(original));
      const pending = new Subject<PublicProfile>();
      saveProfile.mockReturnValueOnce(pending);
      const fixture = await openSettings();
      const component = fixture.componentInstance;
      const saving = component['performProfileSave']();

      if (action === 'escrever') component['onHighlightInput']('Elevador');
      if (action === 'adicionar') {
        component['newHighlight'].set('Elevador');
        component['addHighlight']();
      }
      if (action === 'remover') component['removeHighlight'](0);
      pending.next({ ...original, version: 1 });
      await saving;

      expect(component['highlights']()).toEqual(highlights);
      expect(component['newHighlight']()).toBe(draft);
      expect(component['profileForm'].dirty).toBe(true);
      expect(component['profileNotice']()).toContain('alterações mais recentes por guardar');
      expect(component.hasUnsavedChanges()).toBe(true);
      fixture.destroy();
    },
  );

  it('ignora a resposta de guardar o perfil anterior ao recarregamento', async () => {
    const pending = new Subject<PublicProfile>();
    saveProfile.mockReturnValueOnce(pending);
    const fixture = await openSettings();
    const component = fixture.componentInstance;
    component['onHighlightInput']('Estacionamento');
    const saving = component['performProfileSave']();
    profile.mockReturnValueOnce(of({ ...defaultProfile, highlights: ['Elevador'], version: 2 }));

    await component['loadProfile']();
    pending.next({ ...defaultProfile, highlights: ['Estacionamento'], version: 1 });
    await saving;

    expect(component['profileVersion']).toBe(2);
    expect(component['highlights']()).toEqual(['Elevador']);
    expect(component.hasUnsavedChanges()).toBe(false);
    expect(component['profileNotice']()).toBeNull();
    expect(component['profileSaving']()).toBe(false);
    fixture.destroy();
  });

  it('mostra os códigos QR quando o slug está configurado', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    root.querySelector<HTMLButtonElement>('#online-booking-tab-pagina-publica')!.click();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const qr = root.querySelector<HTMLElement>('gf-online-booking-qr-codes');
    expect(qr).not.toBeNull();
    expect(qr!.closest('form')).toBeNull();
    expect(qr!.querySelectorAll('article')).toHaveLength(3);
    expect(qr!.querySelectorAll('svg')).toHaveLength(3);
    expect(qr!.textContent).toContain('/g/teste');
    expect(qr!.textContent).toContain('/marcar/teste');
    expect(qr!.textContent).toContain('/marcar/teste/conta');
    fixture.destroy();
  });

  it('mostra o cartão de qualidade com a contagem de pontos essenciais e a pré-visualização', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    const card = root.querySelector<HTMLElement>('gf-online-booking-quality-card')!;
    expect(card).not.toBeNull();
    expect(card.textContent).toContain('Qualidade da página pública');
    // Sem equipamentos publicados o item não se aplica: 7 pontos essenciais, nenhum OK.
    expect(card.textContent).toContain('0 de 7 pontos essenciais');
    expect(card.textContent).toContain('Em falta');
    expect(card.textContent).toContain('Imagem de capa');
    expect(card.textContent).toContain('Frase de apresentação');
    expect(card.textContent).toContain('Aviso de privacidade');
    const preview = card.querySelector<HTMLAnchorElement>('a[href="/g/teste"]');
    expect(preview?.textContent).toContain('Pré-visualizar página');
    expect(preview?.getAttribute('target')).toBe('_blank');
    fixture.destroy();
  });

  it('mostra o estado concluído adequado quando todos os pontos essenciais estão OK', async () => {
    readiness.mockReturnValue(
      of({
        bookablePractitioners: [{ id: 'ana', name: 'Ana', hasPublishedPhoto: false }],
        unavailablePractitioners: [],
      }),
    );
    const api = TestBed.inject(OnlineBookingApi) as unknown as {
      settings: ReturnType<typeof vi.fn>;
    };
    api.settings = vi.fn().mockReturnValue(
      of({
        enabled: true,
        slug: 'teste',
        minNoticeHours: 0,
        maxDaysAhead: 30,
        serviceIds: ['s1'],
        intro: null,
        privacyNotice: 'Aviso de privacidade do gabinete.',
        version: 1,
      }),
    );
    const clinic = TestBed.inject(ClinicApi) as unknown as {
      services: ReturnType<typeof vi.fn>;
      equipment: ReturnType<typeof vi.fn>;
    };
    clinic.services = vi.fn().mockReturnValue(
      of([
        {
          id: 's1',
          name: 'Marcação',
          durationMinutes: 30,
          price: 0,
          active: true,
          description: 'Avaliação inicial da condição.',
        },
      ]),
    );
    clinic.equipment = vi.fn().mockReturnValue(of([]));
    profile.mockReturnValue(
      of({
        ...defaultProfile,
        tagline: 'Fisioterapia e reabilitação no centro de Lisboa',
        addressLine: 'Avenida da Liberdade, 120',
        postalCode: '1250-146',
        city: 'Lisboa',
        phone: '+351 210 000 000',
        openingHours: 'Segunda a sexta: 09:00–19:00',
        highlights: ['Estacionamento'],
        hasCoverPhoto: true,
        version: 1,
      }),
    );

    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const card = (fixture.nativeElement as HTMLElement).querySelector(
      'gf-online-booking-quality-card',
    )!;
    expect(card.textContent).toContain('7 de 7 pontos essenciais');
    expect(card.textContent).toContain(
      'Página publicada com todos os pontos essenciais concluídos.',
    );
    expect(card.textContent).toContain('Editar');
    expect(card.textContent).toContain('Corrigir');
    // Os pontos concluídos ficam recolhidos; os seus «Editar» têm o alvo de toque de 44 px.
    const folded = card.querySelector<HTMLDetailsElement>('details')!;
    expect(folded.open).toBe(false);
    expect(folded.querySelector('summary')?.textContent).toContain('Pontos concluídos (9)'); // 7 essenciais + 2 que não se aplicam
    const editControls = Array.from(card.querySelectorAll('a, button')).filter(
      (el) => el.textContent?.trim() === 'Editar',
    );
    expect(editControls.length).toBeGreaterThan(0);
    for (const control of editControls) {
      expect(folded.contains(control)).toBe(true);
      expect(control.className).toContain('min-h-11');
    }
    // O que ainda falta (recomendações) continua visível fora da secção recolhida.
    const corrigir = Array.from(card.querySelectorAll('a, button')).find(
      (el) => el.textContent?.trim() === 'Corrigir',
    );
    expect(corrigir && folded.contains(corrigir)).toBe(false);
    // Sem chamadas N+1 de fotografias ao abrir o ecrã.
    expect(photo).not.toHaveBeenCalled();
    expect(equipmentPhoto).not.toHaveBeenCalled();
    fixture.destroy();
  });

  it('mostra «Pronta a publicar» quando todos os pontos estão OK mas a página ainda está oculta', async () => {
    readiness.mockReturnValue(
      of({
        bookablePractitioners: [{ id: 'ana', name: 'Ana', hasPublishedPhoto: true }],
        unavailablePractitioners: [],
      }),
    );
    const api = TestBed.inject(OnlineBookingApi) as unknown as {
      settings: ReturnType<typeof vi.fn>;
    };
    api.settings = vi.fn().mockReturnValue(
      of({
        enabled: false,
        slug: 'teste',
        minNoticeHours: 0,
        maxDaysAhead: 30,
        serviceIds: ['s1'],
        intro: null,
        privacyNotice: 'Aviso de privacidade do gabinete.',
        version: 1,
      }),
    );
    const clinic = TestBed.inject(ClinicApi) as unknown as {
      services: ReturnType<typeof vi.fn>;
      equipment: ReturnType<typeof vi.fn>;
    };
    clinic.services = vi.fn().mockReturnValue(
      of([
        {
          id: 's1',
          name: 'Marcação',
          durationMinutes: 30,
          price: 0,
          active: true,
          description: 'Avaliação inicial da condição.',
        },
      ]),
    );
    clinic.equipment = vi.fn().mockReturnValue(
      of([
        {
          id: 'eq-1',
          name: 'Laser',
          active: true,
          published: true,
          publicDescription: 'Descrição pública.',
          hasPublishedPhoto: true,
          version: 1,
        },
      ]),
    );
    profile.mockReturnValue(
      of({
        ...defaultProfile,
        tagline: 'Fisioterapia e reabilitação no centro de Lisboa',
        addressLine: 'Avenida da Liberdade, 120',
        postalCode: '1250-146',
        city: 'Lisboa',
        phone: '+351 210 000 000',
        openingHours: 'Segunda a sexta: 09:00–19:00',
        highlights: ['Estacionamento'],
        hasCoverPhoto: true,
        version: 1,
      }),
    );

    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const card = (fixture.nativeElement as HTMLElement).querySelector(
      'gf-online-booking-quality-card',
    )!;
    expect(card.textContent).toContain('8 de 8 pontos essenciais');
    expect(card.textContent).toContain('Pronta a publicar.');
    expect(card.querySelector('a[href="/g/teste"]')).toBeNull();
    expect(photo).not.toHaveBeenCalled();
    expect(equipmentPhoto).not.toHaveBeenCalled();
    fixture.destroy();
  });

  it('atualiza o cartão de qualidade imediatamente ao guardar ou remover a imagem de capa', async () => {
    saveCoverPhoto.mockReturnValue(of({ pngBase64: 'AQ==', version: 1 }));
    deleteCoverPhoto.mockReturnValue(of({ pngBase64: null, version: 2 }));
    const { editor, button, chooseImage, render } = await openCoverEditor();
    const card = editor.closest('.mx-auto')!.querySelector('gf-online-booking-quality-card')!;
    const coverRow = () =>
      Array.from(card.querySelectorAll('li')).find((li) =>
        li.textContent?.includes('Imagem de capa'),
      )!;

    expect(coverRow().textContent).toContain('Em falta');
    await chooseImage();
    button('Guardar imagem de capa').click();
    await render();
    expect(coverRow().textContent).toContain('OK');

    button('Remover imagem de capa').click();
    await render();
    button('Guardar imagem de capa').click();
    await render();
    expect(coverRow().textContent).toContain('Em falta');
  });

  it('mostra erro explícito com «Tentar novamente» quando equipamentos ou equipa falham', async () => {
    readiness
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(
        of({
          bookablePractitioners: [{ id: 'ana', name: 'Ana', hasPublishedPhoto: true }],
          unavailablePractitioners: [],
        }),
      );
    const clinic = TestBed.inject(ClinicApi) as unknown as {
      equipment: ReturnType<typeof vi.fn>;
    };
    clinic.equipment = vi
      .fn()
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(of([]));

    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const card = (fixture.nativeElement as HTMLElement).querySelector(
      'gf-online-booking-quality-card',
    )!;
    expect(card.textContent).toContain('Não foi possível verificar os equipamentos.');
    expect(card.textContent).not.toContain('Sem equipamentos publicados na página.');
    expect(card.textContent).toContain('Não foi possível verificar a equipa.');

    const retryButtons = Array.from(card.querySelectorAll('button')).filter(
      (b) => b.textContent?.trim() === 'Tentar novamente',
    );
    expect(retryButtons).toHaveLength(2);
    for (const retry of retryButtons) retry.click();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    expect(card.textContent).not.toContain('Não foi possível verificar os equipamentos.');
    expect(card.textContent).not.toContain('Não foi possível verificar a equipa.');
    fixture.destroy();
  });

  it('recupera os serviços após falha de carga sem os apresentar como inexistentes', async () => {
    readiness.mockReturnValue(of({ bookablePractitioners: [], unavailablePractitioners: [] }));
    const api = TestBed.inject(OnlineBookingApi) as unknown as {
      settings: ReturnType<typeof vi.fn>;
    };
    api.settings = vi
      .fn()
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValue(
        of({
          enabled: false,
          slug: 'teste',
          minNoticeHours: 0,
          maxDaysAhead: 30,
          serviceIds: ['s1'],
          intro: null,
          version: 1,
        }),
      );
    const clinic = TestBed.inject(ClinicApi) as unknown as { services: ReturnType<typeof vi.fn> };
    clinic.services = vi
      .fn()
      .mockReturnValue(
        of([{ id: 's1', name: 'Consulta fictícia', active: true, durationMinutes: 30 }]),
      );
    const fixture = await openSettings();
    const root = fixture.nativeElement as HTMLElement;
    root.querySelector<HTMLButtonElement>('#online-booking-tab-servicos-equipa')!.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(root.textContent).not.toContain('Ainda não há serviços ativos');
    const retry = Array.from(root.querySelectorAll('gf-alert button')).find(
      (item) => item.textContent?.trim() === 'Tentar novamente' && !item.closest('[hidden]'),
    ) as HTMLButtonElement;
    expect(retry).toBeDefined();
    retry.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(root.textContent).toContain('Consulta fictícia');
    expect(root.textContent).not.toContain('Tentar novamente');
    fixture.destroy();
  });

  it('pede confirmação ao ativar a marcação com pontos essenciais em falta', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const api = TestBed.inject(OnlineBookingApi) as unknown as {
      settings: ReturnType<typeof vi.fn>;
    };
    api.settings = vi.fn().mockReturnValue(
      of({
        enabled: false,
        slug: 'teste',
        minNoticeHours: 0,
        maxDaysAhead: 30,
        serviceIds: [],
        intro: null,
        version: 1,
      }),
    );
    saveSettings.mockReturnValue(of({ slug: 'teste', enabled: true, version: 2 }));

    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    const render = async () => {
      await new Promise((resolve) => setTimeout(resolve, 0));
      fixture.detectChanges();
    };

    const root = fixture.nativeElement as HTMLElement;
    const enabledBox = root.querySelector<HTMLInputElement>('input[formcontrolname="enabled"]')!;
    enabledBox.click();
    fixture.detectChanges();
    root.querySelectorAll('form')[0].dispatchEvent(new Event('submit', { cancelable: true }));
    await render();

    expect(saveSettings).not.toHaveBeenCalled();
    expect(root.textContent).toContain('A página vai ficar visível com estes pontos em falta');
    expect(root.textContent).toContain('Frase de apresentação');

    // «Voltar» cancela sem gravar.
    const back = Array.from(root.querySelectorAll('button')).find(
      (b) => b.textContent?.trim() === 'Voltar',
    )!;
    back.click();
    await render();
    expect(saveSettings).not.toHaveBeenCalled();

    // Nova submissão e confirmação explícita gravam.
    root.querySelectorAll('form')[0].dispatchEvent(new Event('submit', { cancelable: true }));
    await render();
    const publishAnyway = Array.from(root.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Publicar mesmo assim'),
    )!;
    publishAnyway.click();
    await render();
    expect(saveSettings).toHaveBeenCalledWith(
      expect.objectContaining({ enabled: true, version: 1 }),
    );
    fixture.destroy();
  });

  it('o «Corrigir» da frase de apresentação muda para o separador da página pública', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    const render = async () => {
      await new Promise((resolve) => setTimeout(resolve, 0));
      fixture.detectChanges();
    };

    const root = fixture.nativeElement as HTMLElement;
    const card = root.querySelector<HTMLElement>('gf-online-booking-quality-card')!;
    const row = Array.from(card.querySelectorAll('li')).find((li) =>
      li.textContent?.includes('Frase de apresentação'),
    )!;
    row.querySelector('button')!.click();
    await render();

    expect(
      root.querySelector('#online-booking-tab-pagina-publica')?.getAttribute('aria-selected'),
    ).toBe('true');
    fixture.destroy();
  });

  it('avisa quando a imagem de capa tem menos de 1600×900 px', async () => {
    const { editor, chooseImage } = await openCoverEditor();
    await chooseImage(800, 450);
    expect(editor.textContent).toContain('mínimo de 1600×900 px');
  });

  it('valida tipo e tamanho da capa antes de descodificar o ficheiro', async () => {
    const { editor, render } = await openCoverEditor();
    const decode = vi.fn();
    vi.stubGlobal('createImageBitmap', decode);
    const input = editor.querySelector<HTMLInputElement>('input[type="file"]')!;
    try {
      Object.defineProperty(input, 'files', {
        value: [new File(['<svg/>'], 'cover.svg', { type: 'image/svg+xml' })],
        configurable: true,
      });
      input.dispatchEvent(new Event('change'));
      await render();
      expect(decode).not.toHaveBeenCalled();
      expect(editor.textContent).toContain('JPEG, PNG ou WebP até 10 MiB');

      const oversized = new File(['x'], 'huge.png', { type: 'image/png' });
      Object.defineProperty(oversized, 'size', { value: 10 * 1024 * 1024 + 1 });
      Object.defineProperty(input, 'files', { value: [oversized], configurable: true });
      input.dispatchEvent(new Event('change'));
      await render();
      expect(decode).not.toHaveBeenCalled();
    } finally {
      vi.unstubAllGlobals();
    }
  });

  async function openSettings() {
    TestBed.inject(Session).user.set(administrator);
    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    return fixture;
  }

  const leave = (component: OnlineBookingSettingsPage, url = '/hoje') =>
    TestBed.runInInjectionContext(() =>
      confirmDraftDeparture(
        component,
        {} as never,
        { url: '/marcacao-online?tab=marcacao' } as never,
        { url } as never,
      ),
    );

  it('bloquear o ecrã, terminar sessão ou perder a sessão não espera pela confirmação do rascunho', async () => {
    const fixture = await openSettings();
    const component = fixture.componentInstance;
    const root = fixture.nativeElement as HTMLElement;
    try {
      component['form'].controls.intro.setValue('rascunho por guardar');
      component['form'].markAsDirty();
      fixture.detectChanges();
      expect(component.hasUnsavedChanges()).toBe(true);

      expect(leave(component, '/bloqueado?returnUrl=%2Fmarcacao-online')).toBe(true);
      expect(leave(component, '/entrar')).toBe(true);
      expect(leave(component, '/assinar/pedido-ficticio')).toBe(true);
      expect(leave(component, '/estabelecimentos')).toBe(true);
      TestBed.inject(Session).user.set(null);
      expect(leave(component, '/hoje')).toBe(true);
      fixture.detectChanges();
      expect(root.textContent).not.toContain('Sair sem guardar');
    } finally {
      fixture.destroy();
    }
  });

  it('o guard de saída deixa passar sem alterações e pede confirmação com o rascunho sujo', async () => {
    const fixture = await openSettings();
    const component = fixture.componentInstance;
    const root = fixture.nativeElement as HTMLElement;
    try {
      expect(component.hasUnsavedChanges()).toBe(false);
      expect(leave(component)).toBe(true);

      component['form'].controls.intro.setValue('rascunho por guardar');
      component['form'].markAsDirty();
      fixture.detectChanges();
      expect(component.hasUnsavedChanges()).toBe(true);

      expect(leave(component, '/marcacao-online?tab=pagina-publica')).toBe(true);
      const decision = leave(component);
      expect(decision).not.toBe(true);
      const values: boolean[] = [];
      (decision as Observable<boolean>).subscribe((v) => values.push(v));
      fixture.detectChanges();
      expect(root.textContent).toContain('Sair sem guardar');

      const stay = Array.from(root.querySelectorAll('button')).find((b) =>
        b.textContent?.includes('Continuar a editar'),
      )!;
      stay.click();
      fixture.detectChanges();
      expect(values).toEqual([false]);
      expect(root.textContent).not.toContain('Sair sem guardar');

      const again = leave(component);
      const confirmed: boolean[] = [];
      (again as Observable<boolean>).subscribe((v) => confirmed.push(v));
      fixture.detectChanges();
      const leaveButton = Array.from(root.querySelectorAll('button')).find((b) =>
        b.textContent?.includes('Sair sem guardar'),
      )!;
      leaveButton.click();
      fixture.detectChanges();
      expect(confirmed).toEqual([true]);
    } finally {
      fixture.destroy();
    }
  });

  it('o beforeunload só avisa o browser quando há alterações por guardar', async () => {
    const fixture = await openSettings();
    const component = fixture.componentInstance;
    try {
      const clean = new Event('beforeunload', { cancelable: true });
      window.dispatchEvent(clean);
      expect(clean.defaultPrevented).toBe(false);

      component['form'].controls.intro.setValue('rascunho por guardar');
      component['form'].markAsDirty();
      fixture.detectChanges();
      const dirty = new Event('beforeunload', { cancelable: true });
      window.dispatchEvent(dirty);
      expect(dirty.defaultPrevented).toBe(true);
      // Per DOM spec a canceled beforeunload reports returnValue === false.
      expect((dirty as BeforeUnloadEvent).returnValue).toBe(false);
    } finally {
      fixture.destroy();
    }
  });

  it('mantém apenas a resposta mais recente quando cargas do perfil se sobrepõem', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const first = new Subject<PublicProfile>();
    const second = new Subject<PublicProfile>();
    profile
      .mockReturnValueOnce(of(defaultProfile))
      .mockReturnValueOnce(first.asObservable())
      .mockReturnValueOnce(second.asObservable());
    const fixture = await openSettings();
    const component = fixture.componentInstance;

    void component['loadProfile']();
    void component['loadProfile']();
    expect(profile).toHaveBeenCalledTimes(3);

    second.next({ ...defaultProfile, tagline: 'Resposta recente', version: 7 });
    second.complete();
    await new Promise((resolve) => setTimeout(resolve, 0));
    first.next({ ...defaultProfile, tagline: 'Resposta antiga', version: 9 });
    first.complete();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    expect(component['profileForm'].controls.tagline.value).toBe('Resposta recente');
    expect(component['profileLoading']()).toBe(false);
    expect(component['profileLoaded']()).toBe(true);
    fixture.destroy();
  });

  it('ignora a resposta de guardar o perfil depois de trocar de estabelecimento', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const pending = new Subject<PublicProfile>();
    saveProfile.mockReturnValue(pending.asObservable());
    const fixture = await openSettings();
    const component = fixture.componentInstance;
    const session = TestBed.inject(Session);
    const epochBefore = session.contextEpoch();

    const saving = component['performProfileSave']();
    expect(saveProfile).toHaveBeenCalled();

    session.selectEstablishment('outra-clinica');
    expect(session.contextEpoch()).toBeGreaterThan(epochBefore);

    pending.next({ ...defaultProfile, tagline: 'Resposta antiga', version: 9 });
    pending.complete();
    await saving;
    fixture.detectChanges();

    expect(component['profileForm'].controls.tagline.value).not.toBe('Resposta antiga');
    expect(component['profileNotice']()).toBeNull();
    expect(component['profileError']()).toBeNull();
    session.selectEstablishment(null);
    fixture.destroy();
  });
});
