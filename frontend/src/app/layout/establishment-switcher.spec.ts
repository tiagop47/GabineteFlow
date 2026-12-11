import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { provideRouter, RouterOutlet } from '@angular/router';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { Auth, EstablishmentChoice, Session } from '../core/auth';
import { ClinicApi } from '../core/clinic-api';
import { User } from '../core/models';
import { ToastService } from '../shared/ui/toast';
import { Observable, of } from 'rxjs';
import { Shell } from './shell';

const leader: User = {
  id: 'leader',
  name: 'Líder Fictício',
  roles: ['Admin'],
  clinicId: 'clinic-a',
  clinicName: 'Gabinete A',
  timeZone: 'Europe/Lisbon',
  organizationId: 'org-a',
  organizationRole: 'Leader',
  capabilities: ['Team.Manage'],
};

const choices: EstablishmentChoice[] = [
  { id: 'clinic-a', organizationId: 'org-a', organizationName: 'Empresa', name: 'Gabinete A' },
  { id: 'clinic-b', organizationId: 'org-a', organizationName: 'Empresa', name: 'Gabinete B' },
  { id: 'clinic-c', organizationId: 'org-a', organizationName: 'Empresa', name: 'Gabinete C' },
];

const tick = () => new Promise((resolve) => setTimeout(resolve));

describe('Seletor de gabinete', () => {
  let fixture: ComponentFixture<Shell>;
  let auth: {
    establishments: ReturnType<typeof vi.fn>;
    selectEstablishment: ReturnType<typeof vi.fn>;
  };

  async function settle(): Promise<void> {
    for (let i = 0; i < 3; i++) {
      await tick();
      fixture.detectChanges();
      await fixture.whenStable();
    }
  }

  function el(): HTMLElement {
    return fixture.nativeElement as HTMLElement;
  }

  function trigger(): HTMLButtonElement {
    return el().querySelector<HTMLButtonElement>('.establishment-switcher-btn')!;
  }

  function panel(): HTMLElement | null {
    return el().querySelector<HTMLElement>('#establishment-panel');
  }

  function options(): HTMLButtonElement[] {
    return Array.from(el().querySelectorAll<HTMLButtonElement>('[data-switcher-option]'));
  }

  function key(target: Element, name: string): void {
    target.dispatchEvent(new KeyboardEvent('keydown', { key: name, bubbles: true }));
  }

  async function open(): Promise<void> {
    trigger().click();
    await settle();
  }

  beforeEach(async () => {
    auth = {
      establishments: vi.fn(async () => choices),
      selectEstablishment: vi.fn(async () => undefined),
    };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: Auth, useValue: auth },
        { provide: ClinicApi, useValue: {} },
      ],
    });
    const session = TestBed.inject(Session);
    session.user.set(leader);
    session.setDefaultEstablishment('clinic-a');
    fixture = TestBed.createComponent(Shell);
    document.body.appendChild(fixture.nativeElement);
    await settle();
  });

  afterEach(() => {
    fixture.destroy();
    (fixture.nativeElement as HTMLElement).remove();
  });

  it('CX-101 asks the active POS before it changes the session establishment', async () => {
    const outlet = fixture.debugElement
      .query(By.directive(RouterOutlet))
      .injector.get(RouterOutlet);
    const confirmEstablishmentSwitch = vi
      .fn<(change: () => Promise<void>) => Promise<boolean>>()
      .mockResolvedValueOnce(false)
      .mockImplementationOnce(async (change) => {
        await change();
        return true;
      });
    vi.spyOn(outlet, 'isActivated', 'get').mockReturnValue(true);
    vi.spyOn(outlet, 'component', 'get').mockReturnValue({ confirmEstablishmentSwitch });
    await open();
    await fixture.componentInstance.switchEstablishment('clinic-b');
    expect(confirmEstablishmentSwitch).toHaveBeenCalledOnce();
    expect(auth.selectEstablishment).not.toHaveBeenCalled();
    await fixture.componentInstance.switchEstablishment('clinic-b');
    expect(auth.selectEstablishment).toHaveBeenCalledExactlyOnceWith('clinic-b');
  });

  it('recusa mudar de gabinete com um formulário por guardar e explica como continuar', async () => {
    const form = document.createElement('form');
    form.className = 'ng-dirty';
    document.body.appendChild(form);
    try {
      await open();
      options()
        .find((option) => option.dataset['establishmentId'] === 'clinic-b')!
        .click();
      await settle();

      expect(auth.selectEstablishment).not.toHaveBeenCalled();
      expect(TestBed.inject(Session).user()?.clinicId).toBe('clinic-a');
      expect(panel()?.querySelector('[role="alert"]')?.textContent).toContain(
        'Guarde ou descarte as alterações antes de mudar de gabinete.',
      );
    } finally {
      form.remove();
    }
  });

  it('pede à página com rascunho confirmação antes de mudar de gabinete', async () => {
    const outlet = fixture.debugElement
      .query(By.directive(RouterOutlet))
      .injector.get(RouterOutlet);
    const requestLeaveConfirmation = vi
      .fn<() => Observable<boolean>>()
      .mockReturnValueOnce(of(false))
      .mockReturnValueOnce(of(true));
    vi.spyOn(outlet, 'isActivated', 'get').mockReturnValue(true);
    vi.spyOn(outlet, 'component', 'get').mockReturnValue({
      hasUnsavedChanges: () => true,
      requestLeaveConfirmation,
    });
    await open();
    await fixture.componentInstance.switchEstablishment('clinic-b');
    expect(auth.selectEstablishment).not.toHaveBeenCalled();
    await fixture.componentInstance.switchEstablishment('clinic-b');
    expect(auth.selectEstablishment).toHaveBeenCalledExactlyOnceWith('clinic-b');
  });

  it('recusa mudar de gabinete quando há formulário por guardar mesmo se a página reportar sem rascunho próprio', async () => {
    const outlet = fixture.debugElement
      .query(By.directive(RouterOutlet))
      .injector.get(RouterOutlet);
    vi.spyOn(outlet, 'isActivated', 'get').mockReturnValue(true);
    vi.spyOn(outlet, 'component', 'get').mockReturnValue({
      hasUnsavedChanges: () => false,
      requestLeaveConfirmation: () => of(true),
    });
    const form = document.createElement('form');
    form.className = 'ng-dirty';
    document.body.appendChild(form);
    try {
      await open();
      await fixture.componentInstance.switchEstablishment('clinic-b');
      await settle();

      expect(auth.selectEstablishment).not.toHaveBeenCalled();
      expect(panel()?.querySelector('[role="alert"]')?.textContent).toContain(
        'Guarde ou descarte as alterações antes de mudar de gabinete.',
      );
    } finally {
      form.remove();
    }
  });

  it('usa um grupo de botões sem listbox nem controlos aninhados', async () => {
    await open();
    const root = panel()!;
    expect(trigger().getAttribute('aria-expanded')).toBe('true');
    expect(trigger().getAttribute('aria-controls')).toBe('establishment-panel');
    expect(trigger().hasAttribute('aria-haspopup')).toBe(false);
    expect(root.querySelector('[role="listbox"], [role="option"]')).toBeNull();
    expect(root.querySelector('button button, button a, a button')).toBeNull();
    expect(root.getAttribute('aria-labelledby')).toBe('establishment-panel-title');

    const current = options().find((option) => option.dataset['establishmentId'] === 'clinic-a')!;
    expect(current.getAttribute('aria-current')).toBe('true');
    expect(options().filter((option) => option.hasAttribute('aria-current'))).toHaveLength(1);
    expect(root.querySelector('[aria-label="Predefinir Gabinete B"]')).not.toBeNull();
    expect(root.querySelector('[aria-label="Predefinir Gabinete A"]')).toBeNull();
  });

  it('abre no gabinete atual, navega com setas/Home/End e Escape devolve o foco', async () => {
    await open();
    expect(document.activeElement?.getAttribute('data-establishment-id')).toBe('clinic-a');

    key(document.activeElement!, 'ArrowDown');
    expect(document.activeElement?.getAttribute('data-establishment-id')).toBe('clinic-b');
    key(document.activeElement!, 'End');
    expect(document.activeElement?.getAttribute('data-establishment-id')).toBe('clinic-c');
    key(document.activeElement!, 'ArrowDown');
    expect(document.activeElement?.getAttribute('data-establishment-id')).toBe('clinic-a');
    key(document.activeElement!, 'ArrowUp');
    expect(document.activeElement?.getAttribute('data-establishment-id')).toBe('clinic-c');
    key(document.activeElement!, 'Home');
    expect(document.activeElement?.getAttribute('data-establishment-id')).toBe('clinic-a');

    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    await settle();
    expect(panel()).toBeNull();
    expect(document.activeElement).toBe(trigger());
  });

  it('seta para baixo no botão abre o painel', async () => {
    trigger().focus();
    key(trigger(), 'ArrowDown');
    await settle();
    expect(panel()).not.toBeNull();
    expect(document.activeElement?.getAttribute('data-establishment-id')).toBe('clinic-a');
  });

  it('falha de leitura não é apresentada como um único gabinete e permite repetir', async () => {
    // Fresh shell where both the initial read and the read on opening fail.
    fixture.destroy();
    auth.establishments.mockReset();
    auth.establishments
      .mockRejectedValueOnce(new Error('rede'))
      .mockRejectedValueOnce(new Error('rede'));
    fixture = TestBed.createComponent(Shell);
    document.body.appendChild(fixture.nativeElement);
    await settle();
    await open();

    const alert = panel()!.querySelector('[role="alert"]');
    expect(alert?.textContent).toContain('Não foi possível carregar os gabinetes.');
    expect(panel()!.textContent).not.toContain('Apenas 1');
    expect(options()).toHaveLength(0);

    auth.establishments.mockResolvedValueOnce(choices);
    panel()!.querySelector<HTMLButtonElement>('.dropdown-retry')!.click();
    await settle();
    expect(panel()!.querySelector('[role="alert"]')).toBeNull();
    expect(options()).toHaveLength(3);
    expect(document.activeElement?.getAttribute('data-establishment-id')).toBe('clinic-a');
  });

  it('resposta antiga da lista não substitui a mais recente', async () => {
    let resolveSlow!: (value: EstablishmentChoice[]) => void;
    auth.establishments
      .mockImplementationOnce(() => new Promise((resolve) => (resolveSlow = resolve)))
      .mockResolvedValueOnce([choices[0], choices[1]]);
    await open(); // slow request
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    await settle();
    await open(); // fast request
    resolveSlow(choices);
    await settle();
    expect(options()).toHaveLength(2);
  });

  it('predefinir anuncia a alteração, emite aviso visível e mantém o foco na mesma linha', async () => {
    await open();
    panel()!.querySelector<HTMLButtonElement>('[aria-label="Predefinir Gabinete B"]')!.click();
    await settle();
    expect(TestBed.inject(Session).defaultEstablishmentId()).toBe('clinic-b');
    expect(panel()!.querySelector('[aria-label="Predefinir Gabinete B"]')).toBeNull();
    expect(document.activeElement?.getAttribute('data-establishment-id')).toBe('clinic-b');
    expect(panel()!.querySelector('[role="status"]')?.textContent).toContain(
      'Gabinete B é agora o gabinete predefinido.',
    );
    expect(TestBed.inject(ToastService).toasts()).toEqual(
      expect.arrayContaining([
        expect.objectContaining({
          message: 'Gabinete B é agora o gabinete predefinido.',
          tone: 'success',
        }),
      ]),
    );
    expect(el().querySelector('gf-toast-outlet')?.textContent).toContain(
      'Gabinete B é agora o gabinete predefinido.',
    );
  });

  it('expõe nomes completos em title e mostra «A mudar…» durante a troca de gabinete', async () => {
    let resolveSwitch!: () => void;
    auth.selectEstablishment.mockImplementationOnce(
      () => new Promise<void>((resolve) => (resolveSwitch = resolve)),
    );
    await open();

    expect(el().querySelector('.establishment-name')?.getAttribute('title')).toBe('Gabinete A');
    const optionB = options().find((option) => option.dataset['establishmentId'] === 'clinic-b')!;
    expect(optionB.querySelector('.dropdown-item-name')?.getAttribute('title')).toBe('Gabinete B');

    optionB.click();
    fixture.detectChanges();
    expect(trigger().disabled).toBe(true);
    expect(trigger().textContent).toContain('A mudar…');
    expect(optionB.textContent).toContain('A mudar…');

    resolveSwitch();
    await settle();
    expect(trigger().disabled).toBe(false);
    expect(trigger().textContent).not.toContain('A mudar…');
  });

  it('acesso recusado mantém o gabinete, mostra o erro no seletor e atualiza a lista', async () => {
    auth.selectEstablishment.mockRejectedValueOnce(
      new HttpErrorResponse({ status: 403, statusText: 'Forbidden' }),
    );
    await open();
    const callsBefore = auth.establishments.mock.calls.length;
    options()
      .find((option) => option.dataset['establishmentId'] === 'clinic-b')!
      .click();
    await settle();

    expect(auth.selectEstablishment).toHaveBeenCalledWith('clinic-b');
    expect(panel()?.contains(document.activeElement)).toBe(true);
    expect(trigger().disabled).toBe(false);
    expect(panel()?.querySelector('[role="alert"]')?.textContent).toContain(
      'Não tem permissão para esta ação',
    );
    expect(auth.establishments.mock.calls.length).toBeGreaterThan(callsBefore);
    expect(TestBed.inject(Session).user()?.clinicId).toBe('clinic-a');
    key(document.body, 'Escape');
    await settle();
    expect(panel()).toBeNull();
    expect(el().querySelector('.topbar [role="alert"]')).toBeNull();
  });

  it('mostra uma recusa tardia na barra e permite dispensá-la quando o seletor já fechou', async () => {
    let reject!: (reason: unknown) => void;
    auth.selectEstablishment.mockImplementationOnce(
      () => new Promise<void>((_, fail) => (reject = fail)),
    );
    await open();
    options()[1].click();
    key(document.body, 'Escape');
    await settle();
    reject(new HttpErrorResponse({ status: 403 }));
    await settle();

    expect(panel()).toBeNull();
    expect(el().querySelector('.topbar > .switcher-error [role="alert"]')?.textContent).toContain(
      'Não tem permissão',
    );
    expect(el().querySelector('.establishment-dropdown')).toBeNull();
    const dismiss = el().querySelector<HTMLButtonElement>('[aria-label="Fechar aviso"]')!;
    trigger().focus();
    dismiss.focus();
    await settle();
    expect(document.activeElement).toBe(dismiss);
    document.body.click();
    await settle();
    expect(el().querySelector('.topbar [role="alert"]')).toBeNull();
  });

  it('sair do painel com Tab fecha-o sem roubar o foco', async () => {
    await open();
    const outside = document.createElement('button');
    document.body.appendChild(outside);
    options()[0].dispatchEvent(
      new FocusEvent('focusout', { bubbles: true, relatedTarget: outside }),
    );
    await settle();
    expect(panel()).toBeNull();
    expect(document.activeElement).not.toBe(trigger());
    outside.remove();
  });
});
