import { ChangeDetectionStrategy, Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { By } from '@angular/platform-browser';
import { routes } from '../../app.routes';
import { GuardsCheckStart, NavigationEnd, provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { of, Subject, throwError } from 'rxjs';
import { ACCESS_DENIED_NOTIFIER, agendaReader, Auth, Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { Article, ArticleFamily, Sale } from '../../core/models';
import { SaleAttempt, SaleRecoveryStore } from './sale-recovery';
import { Sales } from './sales';
import { ReloadProtection } from '../../core/app-update';
import { SessionPackTemplate, SessionPacksApi } from './session-packs-api';
import { Shell } from '../../layout/shell';
import { ToastService } from '../../shared/ui/toast';

@Component({ template: '', changeDetection: ChangeDetectionStrategy.OnPush })
class Destination {}

const originalShowModal = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'showModal');
beforeEach(() => {
  Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
    configurable: true,
    value: vi.fn(),
  });
});
afterEach(() => {
  if (originalShowModal)
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', originalShowModal);
  else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
});

const article = (id: string, price: number, familyId: string | null = null): Article => ({
  id,
  version: 1,
  code: null,
  name: `Artigo ${id}`,
  kind: 'Product',
  price,
  taxRate: 23,
  familyId,
  active: true,
  sellable: true,
  fromXd: false,
});

const family = (id: string, parentId: string | null = null): ArticleFamily => ({
  id,
  version: 1,
  name: `Família ${id}`,
  parentId,
  sortOrder: 0,
  active: true,
  fromXd: false,
});

const packTemplate = (
  articleId: string,
  sessionCount: number,
  active = true,
): SessionPackTemplate => ({
  id: `t-${articleId}`,
  articleId,
  articleName: `Pack ${articleId}`,
  serviceId: null,
  serviceName: null,
  sessionCount,
  validityDays: null,
  active,
  version: 1,
});

const patient = {
  id: 'p1',
  name: 'Ana Silva',
  email: null,
  phone: null,
  taxNumber: null,
  active: true,
};

const sold: Sale = {
  id: 's',
  reference: 'ABC12345',
  patientId: null,
  patientName: null,
  method: 'Cash',
  total: 10,
  createdAt: '2026-11-01T12:00:00Z',
  voidedAt: null,
  voidReason: null,
  lines: [
    {
      articleId: 'solto',
      name: 'Artigo solto',
      quantity: 1,
      unitPrice: 10,
      taxRate: 23,
      lineTotal: 10,
    },
  ],
};

describe('Sales', () => {
  const salesRoute = routes
    .flatMap((route) => route.children ?? [])
    .find((r) => r.path === 'vendas')!;
  const api = {
    articles: vi.fn(),
    articleFamilies: vi.fn(),
    patients: vi.fn(),
    patient: vi.fn(),
    createPatient: vi.fn(),
    sell: vi.fn(),
    saleByKey: vi.fn(),
    workspace: vi.fn(),
    cashOpening: vi.fn(),
  };
  const packs = { templates: vi.fn() };

  beforeEach(() => {
    vi.resetAllMocks();
    sessionStorage.clear();
    localStorage.clear();
    api.saleByKey.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    api.articleFamilies.mockReturnValue(of([family('a'), family('b', 'a'), family('vazia')]));
    api.articles.mockReturnValue(
      of([
        article('solto', 10),
        article('funda', 5, 'b'),
        { ...article('fora', 1), sellable: false },
      ]),
    );
    api.workspace.mockReturnValue(of({ ticketWidthMm: 80 }));
    api.cashOpening.mockReturnValue(of({ opened: true }));
    packs.templates.mockReturnValue(of([]));
    TestBed.configureTestingModule({
      imports: [Sales],
      providers: [
        provideRouter([
          { path: 'entrar', component: Destination },
          { path: 'bloqueado', component: Destination },
          { path: 'assinar', component: Destination },
          { path: 'estabelecimentos', component: Destination },
          {
            path: '',
            component: Shell,
            children: [
              { path: 'vendas', component: Sales, canDeactivate: salesRoute.canDeactivate },
              { path: 'vendas/historico', component: Destination },
              { path: 'hoje', component: Destination, canActivate: [agendaReader] },
              { path: 'agenda', component: Destination, canActivate: [agendaReader] },
              { path: 'meu-gabinete', component: Destination },
            ],
          },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: ACCESS_DENIED_NOTIFIER,
          deps: [ToastService],
          useFactory:
            (toast: ToastService) =>
            (notice: { message: string; actionLabel: string; action: () => void }) =>
              toast.show(notice.message, {
                tone: 'warning',
                actionLabel: notice.actionLabel,
                action: notice.action,
              }),
        },
        Session,
        { provide: ClinicApi, useValue: api },
        { provide: SessionPacksApi, useValue: packs },
      ],
    });
    TestBed.inject(Session).user.set({
      id: 'operator',
      name: 'Operador',
      roles: ['Reception'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'UTC',
      capabilities: ['Finance.Read'],
    });
  });
  afterEach(() => {
    sessionStorage.clear();
    localStorage.clear();
  });

  async function start() {
    const fixture = TestBed.createComponent(Sales);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    return { fixture, page: fixture.componentInstance as unknown as Page };
  }

  async function openRoutedSales() {
    const harness = await RouterTestingHarness.create('/vendas');
    const saleView = () => harness.routeDebugElement?.query(By.directive(Sales));
    const sales = saleView()!.componentInstance as Sales;
    sales['cart'].set([{ article: article('draft', 10), quantity: 1 }]);
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/auth/establishments').flush([]);
    const router = TestBed.inject(Router);
    const shell = harness.routeDebugElement!.componentInstance as Shell;
    const button = (label: string) => {
      harness.detectChanges();
      return Array.from(harness.routeNativeElement!.querySelectorAll('button')).find(
        (item) => item.textContent?.trim() === label,
      )!;
    };
    return { harness, router, shell, sales, saleView, http, button };
  }

  it('CX-101 asks before ordinary menu navigation and retains the basket on cancellation', async () => {
    const { router, sales, button } = await openRoutedSales();
    const first = router.navigateByUrl('/vendas/historico');
    await vi.waitFor(() => expect(button('Continuar no POS')).toBeDefined());
    button('Continuar no POS').click();
    expect(await first).toBe(false);
    expect(sales['cart']()).toHaveLength(1);
    const second = router.navigateByUrl('/vendas/historico');
    await vi.waitFor(() => expect(button('Descartar e continuar')).toBeDefined());
    button('Descartar e continuar').click();
    expect(await second).toBe(true);
  });

  it.each([
    ['lock', '/bloqueado'],
    ['lock target', '/bloqueado'],
    ['logout', '/entrar'],
    ['other tab logout', '/entrar'],
    ['other tab login', '/entrar'],
    ['clear', '/meu-gabinete'],
    ['signing', '/assinar'],
    ['selection', '/estabelecimentos'],
  ])('CX-101 lets forced navigation %s reach %s despite the basket', async (action, url) => {
    const { router, shell, harness, http, button } = await openRoutedSales();
    if (action === 'lock') {
      void shell.lockScreen();
      harness.detectChanges();
      expect(button('Bloquear mesmo assim')).toBeDefined();
      http.expectNone('/api/auth/logout');
      button('Continuar a trabalhar').click();
      harness.detectChanges();
      expect(router.url).toBe('/vendas');
      expect(button('Bloquear mesmo assim')).toBeUndefined();
      void shell.lockScreen();
      harness.detectChanges();
      button('Bloquear mesmo assim').click();
      http.expectOne('/api/auth/logout').flush(null);
    } else if (action === 'logout') {
      void shell.logout();
      harness.detectChanges();
      http.expectNone('/api/auth/logout');
      button('Terminar sessão mesmo assim').click();
      http.expectOne('/api/auth/logout').flush(null);
    } else if (action.startsWith('other tab')) {
      window.dispatchEvent(
        new StorageEvent('storage', {
          key: 'gabineteflow.session-event',
          newValue: JSON.stringify({
            id: 'auth-change',
            senderId: 'other-tab',
            type: action === 'other tab logout' ? 'logout' : 'login',
            userId: 'another-user',
          }),
        }),
      );
    } else {
      if (action === 'clear') {
        const auth = TestBed.inject(Auth);
        const subscription = router.events.subscribe((event) => {
          if (event instanceof GuardsCheckStart) {
            auth.clearContext();
            subscription.unsubscribe();
          }
        });
      }
      void router.navigateByUrl(url + '?source=test');
    }
    await vi.waitFor(() => {
      harness.detectChanges();
      expect(router.url.split('?')[0]).toBe(url);
    });
    http.verify();
  });

  it('CX-101 settles a pending decision without veto when the shell destroys Sales', async () => {
    const { harness, router, sales } = await openRoutedSales();
    const navigate = router.navigateByUrl('/vendas/historico');
    await vi.waitFor(() => expect(sales['confirmDeparture']()).toBe(true));
    TestBed.inject(Auth).clearContext();
    harness.detectChanges();
    expect(await navigate).toBe(true);
    expect(router.url).toBe('/vendas/historico');
  });

  it('CX-101 real Sales lets the post-switch reload pass after one confirmation', async () => {
    const { router, shell, sales, saleView, http, button, harness } = await openRoutedSales();
    const events: string[] = [];
    const subscription = router.events.subscribe((event) => {
      if (event instanceof NavigationEnd) events.push(event.urlAfterRedirects);
    });
    const change = shell.switchEstablishment('another-clinic');
    await vi.waitFor(() => expect(button('Descartar e continuar')).toBeDefined());
    http.expectNone('/api/auth/me');
    button('Descartar e continuar').click();
    await Promise.resolve();
    http
      .expectOne('/api/auth/me')
      .flush({ ...TestBed.inject(Session).user(), clinicId: 'another-clinic' });
    await change;
    harness.detectChanges();
    expect(events).toEqual(['/vendas']);
    expect(saleView()!.componentInstance).not.toBe(sales);
    expect(saleView()!.componentInstance['cart']()).toEqual([]);
    subscription.unsubscribe();
    http.verify();
  });

  it('CX-101 explains why navigation must wait while a charge is in progress', async () => {
    const { router, sales } = await openRoutedSales();
    const response = new Subject<Sale>();
    api.sell.mockReturnValue(response);
    const charge = sales['finish']();
    expect(api.sell).toHaveBeenCalledOnce();
    expect(await router.navigateByUrl('/vendas/historico')).toBe(false);
    expect(TestBed.inject(ToastService).toasts()[0]?.message).toBe('Aguarde o fim da cobrança');
    response.next(sold);
    await charge;
  });

  it('CX-119 lands directly in the cabinet after switching from Hoje without agenda access', async () => {
    const session = TestBed.inject(Session);
    session.user.update((user) => ({ ...user!, capabilities: ['Agenda.ReadTeam'] }));
    const harness = await RouterTestingHarness.create('/hoje');
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/auth/establishments').flush([]);
    const router = TestBed.inject(Router);
    const started: string[] = [];
    const subscription = router.events.subscribe((event) => {
      if (event instanceof GuardsCheckStart) started.push(event.url);
    });
    const shell = harness.routeDebugElement!.componentInstance as Shell;
    const change = shell.switchEstablishment('another-clinic');
    http.expectOne('/api/auth/me').flush({
      ...session.user(),
      clinicId: 'another-clinic',
      capabilities: [],
    });
    await change;
    const toast = TestBed.inject(ToastService);
    expect(router.url).toBe('/meu-gabinete');
    expect(started).toEqual(['/meu-gabinete']);
    expect(toast.toasts()).toEqual([]);
    await router.navigateByUrl('/agenda');
    expect(router.url).toBe('/meu-gabinete');
    expect(toast.toasts()[0]?.message).toContain('A sua conta não tem acesso à agenda');
    subscription.unsubscribe();
    http.verify();
  });

  it('CX-112 retries the opening read without reloading the POS catalogue', async () => {
    api.cashOpening.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })));
    const { fixture } = await start();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Não foi possível verificar a abertura');
    Array.from(root.querySelectorAll('button'))
      .find((b) => b.textContent?.trim() === 'Verificar abertura novamente')!
      .click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.cashOpening).toHaveBeenCalledTimes(2);
    expect(api.articles).toHaveBeenCalledOnce();
    expect(root.textContent).not.toContain('Não foi possível verificar a abertura');
  });

  it('CX-114 shows empty search and does not copy an ambiguous number to the customer record', async () => {
    api.patients.mockReturnValue(of([]));
    const { fixture } = await start();
    const sales = fixture.componentInstance;
    sales['choosingPatient'].set(true);
    sales['searchPatients']('123456789');
    await new Promise((resolve) => setTimeout(resolve, 270));
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Nenhum cliente encontrado');
    sales['startNewPatient']();
    expect(sales['newPatient']()).toEqual({ name: '', phone: '', taxNumber: '' });
  });

  it('CX-122 prints the sale in the establishment time zone across midnight', async () => {
    TestBed.inject(Session).user.update((user) => ({ ...user!, timeZone: 'Asia/Tokyo' }));
    const { fixture } = await start();
    const timestamp = '2026-11-01T22:15:00Z';
    // 22:15 UTC is already the next morning in Tokyo.
    expect(fixture.componentInstance['ticketDate']({ ...sold, createdAt: timestamp })).toBe(
      '02/11/2026, 07:15',
    );
  });

  it('protects the basket and unresolved sale from an app reload', async () => {
    const { fixture } = await start();
    const sales = fixture.componentInstance;
    const protection = TestBed.inject(ReloadProtection);
    expect(protection.blocked()).toBe(false);
    sales['cart'].set([{ article: article('draft', 10), quantity: 1 }]);
    expect(protection.blocked()).toBe(true);
    sales['cart'].set([]);
    expect(protection.blocked()).toBe(false);
    sales['recoveryUnreadable'].set(true);
    expect(protection.blocked()).toBe(true);
    fixture.destroy();
    expect(protection.blocked()).toBe(false);
  });

  it('cancela pesquisas A → B → A e invalida resultados clicáveis logo ao mudar o texto', async () => {
    const { fixture } = await start();
    const page = fixture.componentInstance;
    const a = new Subject<(typeof patient)[]>();
    const b = new Subject<(typeof patient)[]>();
    const latest = new Subject<(typeof patient)[]>();
    api.patients.mockReturnValueOnce(a).mockReturnValueOnce(b).mockReturnValueOnce(latest);
    page['choosingPatient'].set(true);
    vi.useFakeTimers();
    try {
      page['searchPatients']('Ana');
      fixture.detectChanges();
      expect(
        fixture.nativeElement.querySelector('gf-dialog [role="status"]')?.textContent,
      ).toContain('A procurar clientes');
      await vi.advanceTimersByTimeAsync(250);
      a.next([patient]);
      expect(page['patientResults']()).toEqual([patient]);

      page['searchPatients']('Bruno');
      page['chooseSearchResult'](patient);
      expect(page['patient']()).toBeNull();
      await vi.advanceTimersByTimeAsync(250);
      page['searchPatients']('Ana');
      expect(a.observed).toBe(false);
      expect(b.observed).toBe(false);
      await vi.advanceTimersByTimeAsync(250);
      a.next([patient]);
      expect(page['patientResults']()).toEqual([]);

      page['startNewPatient']();
      expect(latest.observed).toBe(false);
      latest.error(new Error('late'));
      expect(page['patientError']()).toBe('');
      page['backToPatientSearch']();
      page['closePatientDialog']();
      await vi.advanceTimersByTimeAsync(250);
      expect(api.patients).toHaveBeenCalledTimes(3);
      expect(page['searchingPatients']()).toBe(false);
    } finally {
      vi.useRealTimers();
    }
  });

  async function settle(fixture: { detectChanges(): void; whenStable(): Promise<unknown> }) {
    await fixture.whenStable();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
  }

  interface Page {
    tiles(): { articles: Article[] };
    add(article: Article): void;
    setQuantity(line: unknown, quantity: number): void;
    cart(): { article: Article; quantity: number }[];
    total(): number;
    search: { set(value: string): void };
    pageTiles(): { articles: Article[] };
    page(): number;
    pageSize(): number;
    tileCount(): number;
    goToPage(page: number): void;
    changeSearch(text: string): void;
    selectFamily(familyId: string | null): void;
    selectKind(kind: 'all' | 'Service' | 'Product'): void;
    rootFamilies(): ArticleFamily[];
    subfamilyFilter(): { parent: ArticleFamily; children: ArticleFamily[] } | null;
    hasMultipleKinds(): boolean;
    finish(): Promise<void>;
    error: { (): string; set(value: string): void };
    ticket(): Sale | null;
    saleKey: string;
    choosePatient(patient: unknown): void;
    method: { (): string; set(value: string): void };
    pending(): unknown;
    recover(): Promise<void>;
    packTemplatesLoading(): boolean;
    packTemplatesFailed(): boolean;
    paymentError(): string;
    recoveryNote(): string;
    recoveryMismatch(): Sale | null;
    recoveryRejectedNotFound(): boolean;
    confirmingDiscardMismatch(): boolean;
    frozen(): boolean;
    requestDiscardMismatch(): void;
    cancelDiscardMismatch(): void;
    discardMismatchedAttempt(): void;
  }

  it('shows all sellable articles directly on open, hides empty families and never offers unsellable articles', async () => {
    const { fixture, page } = await start();
    expect(page.tiles().articles.map((x) => x.id)).toEqual(['solto', 'funda']);
    expect(page.rootFamilies().map((x) => x.id)).toEqual(['a']);
    const element = fixture.nativeElement as HTMLElement;
    const chipTexts = Array.from(element.querySelectorAll('.sales-chip')).map((el) =>
      el.textContent?.trim(),
    );
    expect(chipTexts).toEqual(['Todas', 'Família a', 'Sem família']);
  });

  it('filters by root family including descendants and refines by subfamily', async () => {
    api.articles.mockReturnValue(
      of([article('solto', 10), article('raiz', 8, 'a'), article('funda', 5, 'b')]),
    );
    const { fixture, page } = await start();
    expect(page.tiles().articles.map((x) => x.id)).toEqual(['solto', 'raiz', 'funda']);

    page.selectFamily('a');
    fixture.detectChanges();
    expect(page.tiles().articles.map((x) => x.id)).toEqual(['raiz', 'funda']);
    expect(page.subfamilyFilter()?.children.map((x) => x.id)).toEqual(['b']);

    page.selectFamily('b');
    fixture.detectChanges();
    expect(page.tiles().articles.map((x) => x.id)).toEqual(['funda']);

    page.selectFamily(null);
    fixture.detectChanges();
    expect(page.tiles().articles.map((x) => x.id)).toEqual(['solto', 'raiz', 'funda']);
    expect(page.subfamilyFilter()).toBeNull();
  });

  it('moves focus to the "Tudo em" button when drilling into an intermediate subfamily (A -> B -> C)', async () => {
    api.articleFamilies.mockReturnValue(of([family('a'), family('b', 'a'), family('c', 'b')]));
    api.articles.mockReturnValue(of([article('deep', 12, 'c')]));
    const { fixture, page } = await start();
    document.body.appendChild(fixture.nativeElement);
    try {
      page.selectFamily('a');
      fixture.detectChanges();
      const bButton = Array.from(
        (fixture.nativeElement as HTMLElement).querySelectorAll<HTMLButtonElement>('.sales-chip'),
      ).find((el) => el.textContent?.trim() === 'Família b')!;
      bButton.focus();
      bButton.click();
      fixture.detectChanges();
      await new Promise((resolve) => setTimeout(resolve));
      expect(document.activeElement?.getAttribute('data-subfamily-all')).toBe('b');
    } finally {
      (fixture.nativeElement as HTMLElement).remove();
    }
  });

  it('shows kind filter only when both services and products exist and filters accurately', async () => {
    const singleKind = await start();
    expect(singleKind.page.hasMultipleKinds()).toBe(false);

    api.articles.mockReturnValue(
      of([article('prod', 10), { ...article('serv', 30), kind: 'Service' as const }]),
    );
    const both = await start();
    expect(both.page.hasMultipleKinds()).toBe(true);
    expect(both.page.tiles().articles.map((x) => x.id)).toEqual(['prod', 'serv']);

    both.page.selectKind('Service');
    expect(both.page.tiles().articles.map((x) => x.id)).toEqual(['serv']);

    both.page.selectKind('Product');
    expect(both.page.tiles().articles.map((x) => x.id)).toEqual(['prod']);

    both.page.selectKind('all');
    expect(both.page.tiles().articles.map((x) => x.id)).toEqual(['prod', 'serv']);
  });

  it('searches across families, ignoring accents and active family filter', async () => {
    api.articles.mockReturnValue(
      of([{ ...article('m', 2, 'b'), name: 'Máscara Facial' }, article('solto', 10)]),
    );
    const { page } = await start();
    page.selectFamily('a');
    page.search.set('solto');
    expect(page.tiles().articles.map((x) => x.id)).toEqual(['solto']);
    page.search.set('mascara');
    expect(page.tiles().articles.map((x) => x.id)).toEqual(['m']);
  });

  it('shows a skeleton with a status while the articles load', async () => {
    const pending = new Subject<Article[]>();
    api.articles.mockReturnValue(pending);
    const fixture = TestBed.createComponent(Sales);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('.sr-only[role="status"]')?.textContent).toContain(
      'A carregar artigos',
    );
    expect(element.querySelector('gf-skeleton')).not.toBeNull();
    pending.next([article('solto', 10)]);
    pending.complete();
    await settle(fixture);
    expect(element.querySelector('gf-skeleton')).toBeNull();
  });

  it('tells an empty search apart from a catalogue without articles', async () => {
    const { fixture, page } = await start();
    await settle(fixture);
    page.changeSearch('inexistente');
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('gf-empty-state')?.textContent).toContain(
      'Nenhum artigo encontrado',
    );

    api.articles.mockReturnValue(of([]));
    const empty = await start();
    await settle(empty.fixture);
    expect(
      (empty.fixture.nativeElement as HTMLElement).querySelector('gf-empty-state')?.textContent,
    ).toContain('Ainda não há artigos para vender');
  });

  it('shows a load failure as an alert, without the empty catalogue, and retries the read', async () => {
    const response = new Subject<Article[]>();
    api.articles
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(response);
    const { fixture } = await start();
    await settle(fixture);
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('gf-alert [role="alert"]')).not.toBeNull();
    expect(element.querySelector('gf-empty-state')).toBeNull();
    const retry = Array.from(element.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Tentar novamente'),
    )!;
    retry.click();
    fixture.detectChanges();
    expect(element.contains(retry)).toBe(true);
    expect(retry.disabled).toBe(true);
    expect(retry.textContent).toContain('A tentar…');
    response.next([article('solto', 10)]);
    await settle(fixture);
    expect(api.articles).toHaveBeenCalledTimes(2);
    expect(element.querySelector('gf-alert [role="alert"]')).toBeNull();
  });

  it('adds up repeated articles and removes a line at zero', async () => {
    const { page } = await start();
    const item = page.tiles().articles[0];
    page.add(item);
    page.add(item);
    expect(page.cart()[0].quantity).toBe(2);
    expect(page.total()).toBe(20);
    page.setQuantity(page.cart()[0], 0);
    expect(page.cart()).toEqual([]);
  });

  describe('pages of tiles', () => {
    const screen = (matches: boolean) =>
      vi.stubGlobal(
        'matchMedia',
        vi.fn(() => ({ matches, addEventListener: vi.fn(), removeEventListener: vi.fn() })),
      );
    const many = (count: number, familyId: string | null = null) =>
      Array.from({ length: count }, (_, i) => article(`a${i}`, 1, familyId));
    const shown = (page: Page) => page.pageTiles().articles.map((x) => x.id);

    afterEach(() => vi.unstubAllGlobals());

    it('shows few tiles on a phone and more on a large screen', async () => {
      api.articles.mockReturnValue(of(many(30)));
      screen(true);
      const phone = (await start()).page;
      expect(phone.pageSize()).toBe(8);
      expect(phone.pageTiles().articles.length).toBeLessThanOrEqual(8);

      screen(false);
      const desktop = (await start()).page;
      expect(desktop.pageSize()).toBe(24);
    });

    it('goes through every sellable article once across pages', async () => {
      api.articles.mockReturnValue(
        of([article('solto', 1), ...many(10), article('dentro', 1, 'a')]),
      );
      api.articleFamilies.mockReturnValue(of([family('a')]));
      screen(true);
      const { page } = await start();
      const seen: string[] = [];
      for (let number = 1; number <= 2; number++) {
        page.goToPage(number);
        seen.push(...shown(page));
      }
      expect(seen).toHaveLength(page.tileCount());
      expect(new Set(seen).size).toBe(page.tileCount());
    });

    it('resets to page 1 when changing family filter', async () => {
      api.articleFamilies.mockReturnValue(of([family('f0')]));
      api.articles.mockReturnValue(of([...many(10), article('x0', 1, 'f0')]));
      screen(true);
      const { page } = await start();
      page.goToPage(2);
      expect(page.page()).toBe(2);
      page.selectFamily('f0');
      expect(page.page()).toBe(1);
      expect(page.pageSize()).toBe(8);
      expect(shown(page)).toEqual(['x0']);
    });

    it('stays on the page when adding to the basket and restarts on a new search', async () => {
      api.articles.mockReturnValue(of(many(30)));
      screen(true);
      const { page } = await start();
      page.goToPage(3);
      page.add(page.pageTiles().articles[0]);
      expect(page.page()).toBe(3);
      page.changeSearch('artigo');
      expect(page.page()).toBe(1);
    });

    it('never stays on a page that no longer exists', async () => {
      api.articles.mockReturnValue(of(many(30)));
      screen(true);
      const { page } = await start();
      page.goToPage(4);
      page.search.set('a1');
      expect(page.page()).toBeLessThanOrEqual(Math.ceil(page.tileCount() / page.pageSize()));
      expect(page.pageTiles().articles.length).toBeGreaterThan(0);
    });
  });

  it('marks session packs in the catalogue and in the basket', async () => {
    packs.templates.mockReturnValue(of([packTemplate('solto', 10)]));
    const { fixture, page } = await start();
    await settle(fixture);
    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('Pack · 10 sessões');
    page.add(page.tiles().articles[0]);
    fixture.detectChanges();
    expect(element.querySelector('.sales-lines')?.textContent).toContain('Pack · 10 sessões');
  });

  it('ignores inactive pack templates', async () => {
    packs.templates.mockReturnValue(of([packTemplate('solto', 10, false)]));
    const { fixture } = await start();
    await settle(fixture);
    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text).toContain('Artigo solto');
    expect(text).not.toContain('Pack ·');
  });

  it('warns and blocks a pack sale without a patient, then sells once one is chosen', async () => {
    packs.templates.mockReturnValue(of([packTemplate('solto', 5)]));
    api.sell.mockReturnValue(of(sold));
    const { fixture, page } = await start();
    page.add(page.tiles().articles[0]);
    fixture.detectChanges();
    const basket = fixture.nativeElement.querySelector('.sales-basket') as HTMLElement;
    expect(basket.textContent).toContain('Selecione um cliente para vender um pack de sessões.');

    await page.finish();
    expect(api.sell).not.toHaveBeenCalled();

    page.choosePatient(patient);
    fixture.detectChanges();
    await page.finish();
    expect(api.sell).toHaveBeenCalledOnce();
    expect(api.sell.mock.calls[0][0].patientId).toBe('p1');
  });

  it.each(['Finalizar', 'Cobrar'])(
    'abre o seletor de cliente de packs através de %s',
    async (label) => {
      packs.templates.mockReturnValue(of([packTemplate('solto', 5)]));
      const { fixture, page } = await start();
      page.add(page.tiles().articles[0]);
      fixture.detectChanges();
      const root = fixture.nativeElement as HTMLElement;
      saleButton(root, label)!.click();
      fixture.detectChanges();
      expect(root.querySelector('gf-dialog h2')?.textContent).toContain('Cliente da venda');
      expect(saleButton(root, 'Confirmar venda')).toBeUndefined();
      expect(api.sell).not.toHaveBeenCalled();
    },
  );

  it('mostra a recusa de caixa fechada sem a mensagem de registo por confirmar', async () => {
    api.sell.mockReturnValue(
      throwError(
        () =>
          new HttpErrorResponse({
            status: 409,
            error: { code: 'SalesCashDayClosed' },
          }),
      ),
    );
    const { fixture, page } = await start();
    page.add(page.tiles().articles[0]);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    saleButton(root, 'Finalizar')!.click();
    fixture.detectChanges();
    saleButton(root, 'Confirmar venda')!.click();
    await settle(fixture);
    const alert = root.querySelector('gf-dialog [role="alert"]');
    expect(alert?.textContent).toContain('O fecho de caixa de hoje já foi feito.');
    expect(alert?.textContent).not.toContain('Não foi possível confirmar o registo da venda.');
  });

  it('never sends prices and clears the basket after the sale', async () => {
    api.sell.mockReturnValue(of(sold));
    const { page } = await start();
    page.add(page.tiles().articles[0]);
    await page.finish();
    expect(api.sell.mock.calls[0][0]).toEqual({
      method: 'Cash',
      patientId: null,
      items: [{ articleId: 'solto', quantity: 1 }],
    });
    expect(page.cart()).toEqual([]);
    expect(page.ticket()).toEqual(sold);
  });

  it('freezes the original intention after an unknown result and retries only that body and key', async () => {
    api.sell.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 0 })));
    const { page } = await start();
    const item = page.tiles().articles[0];
    page.add(item);
    await page.finish();
    page.add(item);
    page.setQuantity(page.cart()[0], 5);
    page.choosePatient(null);
    page.method.set('Card');
    await page.finish();
    expect(page.cart()[0].quantity).toBe(1);
    expect(api.sell.mock.calls[1]).toEqual(api.sell.mock.calls[0]);
    expect(api.sell.mock.calls[1][0].method).toBe('Cash');
    expect(page.pending()).not.toBeNull();
  });

  it('recovers a committed sale with a read after its POST response is lost', async () => {
    api.sell.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 0 })));
    api.saleByKey.mockReturnValue(of(sold));
    const { page } = await start();
    page.add(page.tiles().articles[0]);
    await page.finish();
    expect(api.sell).toHaveBeenCalledOnce();
    expect(api.saleByKey).toHaveBeenCalledWith(api.sell.mock.calls[0][1]);
    expect(page.ticket()).toEqual(sold);
    expect(page.cart()).toEqual([]);
    expect(page.pending()).toBeNull();
  });

  it('restores an uncertain attempt after remount without automatically submitting it', async () => {
    api.sell.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 0 })));
    const first = await start();
    first.page.add(first.page.tiles().articles[0]);
    await first.page.finish();
    const original = api.sell.mock.calls[0];
    first.fixture.destroy();
    const second = await start();
    expect(second.page.pending()).not.toBeNull();
    expect(api.sell).toHaveBeenCalledTimes(1);
    await second.page.finish();
    expect(api.sell.mock.calls[1]).toEqual(original);
  });

  it('blocks edits and repeated clicks while the first sale is still in flight', async () => {
    const response = new Subject<Sale>();
    api.sell.mockReturnValue(response);
    const { page } = await start();
    const item = page.tiles().articles[0];
    page.add(item);
    const pending = page.finish();
    page.add(item);
    page.choosePatient(null);
    await page.finish();
    expect(page.cart()[0].quantity).toBe(1);
    expect(api.sell).toHaveBeenCalledOnce();
    response.next(sold);
    response.complete();
    await pending;
    expect(page.ticket()).toEqual(sold);
  });

  it('allows corrections after a known initial rejection, without a reconciliation POST', async () => {
    api.sell.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 400 })));
    const { page } = await start();
    const item = page.tiles().articles[0];
    page.add(item);
    await page.finish();
    expect(page.pending()).toBeNull();
    expect(api.saleByKey).not.toHaveBeenCalled();
    page.add(item);
    expect(page.cart()[0].quantity).toBe(2);
  });

  it('keeps a failed sale inside the payment dialog and preserves its values and retry key', async () => {
    api.sell.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 0 })));
    const { fixture, page } = await start();
    page.add(page.tiles().articles[0]);
    page.error.set('Aviso anterior da página');
    fixture.detectChanges();
    const click = (root: HTMLElement, label: string) => {
      const button = Array.from(root.querySelectorAll('button')).find(
        (item) => item.textContent?.trim() === label,
      );
      expect(button).toBeTruthy();
      button!.click();
    };
    click(fixture.nativeElement, 'Finalizar');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const dialog = fixture.nativeElement.querySelector('dialog') as HTMLDialogElement;
    const cardBtn = Array.from(dialog.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Cartão'),
    )!;
    expect(cardBtn).toBeTruthy();
    cardBtn.click();
    fixture.detectChanges();
    await page.finish();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('dialog')).toBe(dialog);
    expect(dialog.querySelector('gf-alert')?.textContent?.trim()).toBeTruthy();
    expect(cardBtn.getAttribute('aria-pressed')).toBe('true');
    expect(page.cart()).toHaveLength(1);
    expect(page.total()).toBe(10);
    expect(page.error()).toBe('Aviso anterior da página');
    await page.finish();
    expect(api.sell.mock.calls[1]).toEqual(api.sell.mock.calls[0]);
    fixture.detectChanges();
    click(dialog, 'Cancelar');
    fixture.detectChanges();
    click(fixture.nativeElement, 'Finalizar');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('dialog gf-alert')).toBeNull();
    expect(page.error()).toBe('Aviso anterior da página');
    const reopenedCardBtn = Array.from(
      fixture.nativeElement.querySelectorAll('dialog button') as NodeListOf<HTMLButtonElement>,
    ).find((b) => b.textContent?.includes('Cartão'))!;
    expect(reopenedCardBtn.getAttribute('aria-pressed')).toBe('true');
  });

  it.each([408, 429])(
    'mantém a intenção congelada e consulta /api/sales/by-key em HTTP %s',
    async (status) => {
      api.sell.mockReturnValue(throwError(() => new HttpErrorResponse({ status })));
      const { page } = await start();
      page.add(page.tiles().articles[0]);
      await page.finish();
      const key = api.sell.mock.calls[0][1];
      expect(page.pending()).not.toBeNull();
      expect(api.saleByKey).toHaveBeenCalledWith(key);
    },
  );

  it('does not repeat a pending sale before the pack templates finish loading', async () => {
    const templates = new Subject<SessionPackTemplate[]>();
    packs.templates.mockReturnValue(templates);
    sessionStorage.setItem(
      'gabineteflow.sale-recovery.v1:operator:clinic',
      JSON.stringify({
        key: 'pending-key',
        body: {
          method: 'Cash',
          patientId: 'p1',
          items: [{ articleId: 'solto', quantity: 1 }],
        },
      }),
    );
    api.sell.mockReturnValue(of(sold));
    const fixture = TestBed.createComponent(Sales);
    fixture.detectChanges();
    const page = fixture.componentInstance as unknown as Page;
    expect(page.pending()).not.toBeNull();
    expect(page.packTemplatesLoading()).toBe(true);

    await page.finish();
    expect(api.sell).not.toHaveBeenCalled();

    templates.next([]);
    templates.complete();
    await fixture.whenStable();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    expect(page.packTemplatesLoading()).toBe(false);
    await page.finish();
    expect(api.sell).toHaveBeenCalledOnce();
    expect(api.sell.mock.calls[0][1]).toBe('pending-key');
  });

  it('requires a patient for any new sale while the pack templates cannot be read', async () => {
    packs.templates.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    api.sell.mockReturnValue(of(sold));
    const { page } = await start();
    expect(page.packTemplatesFailed()).toBe(true);
    page.add(page.tiles().articles[0]);
    await page.finish();
    expect(api.sell).not.toHaveBeenCalled();
    expect(page.paymentError()).toContain('packs de sessões');

    page.choosePatient(patient);
    await page.finish();
    expect(api.sell).toHaveBeenCalledOnce();
    expect(api.sell.mock.calls[0][0].patientId).toBe('p1');
  });

  it('keeps the frozen intention and idempotency key when 409 lookup returns 404', async () => {
    packs.templates.mockReturnValue(of([packTemplate('solto', 5)]));
    api.sell
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 409 })))
      .mockReturnValueOnce(of(sold));
    const { fixture, page } = await start();
    const root = fixture.nativeElement as HTMLElement;
    page.add(page.tiles().articles[0]);
    page.choosePatient(patient);
    fixture.detectChanges();

    saleButton(root, 'Finalizar')!.click();
    fixture.detectChanges();
    saleButton(root.querySelector('dialog')!, 'Confirmar venda')!.click();
    await settle(fixture);

    const firstKey = api.sell.mock.calls[0][1];
    expect(api.saleByKey).toHaveBeenCalledWith(firstKey);
    expect(page.pending()).not.toBeNull();
    expect(sessionStorage.getItem(recoveryStorageKey)).toContain(firstKey);
    expect(root.textContent).toContain(
      'A venda ainda não foi encontrada. Repita com a mesma chave',
    );

    // Intention stays frozen: edits cannot mutate the pending sale or rotate its key.
    page.choosePatient(null);
    saleButton(root.querySelector('dialog')!, 'Cancelar')!.click();
    fixture.detectChanges();
    const retryBtn = saleButton(root, 'Repetir venda')!;
    expect(retryBtn).toBeDefined();
    expect(retryBtn.className).toContain('bg-brand-700');

    retryBtn.click();
    await settle(fixture);
    expect(api.sell).toHaveBeenCalledTimes(2);
    expect(api.sell.mock.calls[1]).toEqual(api.sell.mock.calls[0]);
    expect(page.ticket()).toEqual(sold);
    expect(page.pending()).toBeNull();
    expect(sessionStorage.getItem(recoveryStorageKey)).toBeNull();
  });

  it('confirms the sale when a 409 retry finds it was already written', async () => {
    api.sell.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    api.saleByKey.mockReturnValue(of(sold));
    const { page } = await start();
    page.add(page.tiles().articles[0]);
    await page.finish();
    expect(page.ticket()).toEqual(sold);
    expect(page.pending()).toBeNull();
  });

  it.each([
    ['different lines', { ...sold, lines: [{ ...sold.lines[0], articleId: 'outro' }] }],
    ['different patient', { ...sold, patientId: 'p1' }],
    ['different method', { ...sold, method: 'Card' as const }],
  ])(
    'refuses to auto-confirm a recovered sale with %s and keeps the attempt frozen',
    async (_label, mismatched) => {
      api.sell.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
      api.saleByKey.mockReturnValue(of(mismatched));
      const { page } = await start();
      page.add(page.tiles().articles[0]);
      await page.finish();
      expect(api.saleByKey).toHaveBeenCalledOnce();
      expect(page.ticket()).toBeNull();
      expect(page.pending()).not.toBeNull();
      expect(sessionStorage.getItem(recoveryStorageKey)).not.toBeNull();
      expect(page.paymentError()).toContain('não corresponde');
      expect(page.recoveryNote()).toContain('difere do cesto');
      expect(page.recoveryMismatch()?.reference).toBe(mismatched.reference);
      expect(page.recoveryMismatch()?.total).toBe(mismatched.total);
      expect(page.confirmingDiscardMismatch()).toBe(false);
    },
  );

  it('mostra a venda divergente e só liberta o POS depois do descarte confirmado', async () => {
    const mismatched: Sale = {
      ...sold,
      reference: 'FOUND123',
      patientId: 'p1',
      patientName: 'Outra pessoa',
      method: 'Card',
      total: 99,
      lines: [{ ...sold.lines[0], articleId: 'outro', lineTotal: 99 }],
    };
    api.sell.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    api.saleByKey.mockReturnValue(of(mismatched));
    const { fixture, page } = await start();
    page.add(page.tiles().articles[0]);
    await page.finish();
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const store = (fixture.componentInstance as unknown as { sales: { saleKey: string } }).sales;
    const keyBeforeDiscard = store.saleKey;

    expect(page.recoveryMismatch()?.reference).toBe('FOUND123');
    expect(root.textContent).toContain('FOUND123');
    expect(root.textContent).toContain('99,00');
    expect(root.textContent).toContain('Multibanco / Cartão');
    expect(root.querySelector('[role="status"] a[href="/vendas/historico"]')).not.toBeNull();
    expect(saleButton(root, 'Repetir venda')).toBeUndefined();
    expect(saleButton(root, 'Descartar tentativa')).toBeDefined();
    expect(page.frozen()).toBe(true);

    saleButton(root, 'Descartar tentativa')!.click();
    fixture.detectChanges();
    expect(page.confirmingDiscardMismatch()).toBe(true);
    expect(page.pending()).not.toBeNull();
    expect(sessionStorage.getItem(recoveryStorageKey)).toContain(api.sell.mock.calls[0][1]);

    saleButton(root, 'Confirmar descarte')!.click();
    fixture.detectChanges();

    expect(sessionStorage.getItem(recoveryStorageKey)).toBeNull();
    expect(sessionStorage.getItem(`${recoveryStorageKey}:reference`)).toBeNull();
    expect(page.pending()).toBeNull();
    expect(page.recoveryMismatch()).toBeNull();
    expect(page.confirmingDiscardMismatch()).toBe(false);
    expect(page.paymentError()).toBe('');
    expect(page.recoveryNote()).toBe('');
    expect(page.cart()).toHaveLength(1);
    expect(page.frozen()).toBe(false);
    expect(store.saleKey).not.toBe(keyBeforeDiscard);
    expect(api.sell).toHaveBeenCalledTimes(1);
  });

  it.each([false, true])(
    'distingue a recusa de caixa fechada numa repetição (%s)',
    async (retry) => {
      if (retry) storeSale();
      api.sell.mockReturnValue(
        throwError(
          () =>
            new HttpErrorResponse({
              status: 409,
              error: {
                code: 'SalesCashDayClosed',
                title: 'O fecho de caixa de hoje já foi feito.',
              },
            }),
        ),
      );
      const { page } = await start();
      if (!retry) page.add(page.tiles().articles[0]);
      await page.finish();

      expect(page.paymentError()).toContain('O fecho de caixa de hoje já foi feito.');
      expect(page.paymentError()).not.toContain('Não foi possível confirmar o registo da venda.');
      expect(Boolean(page.pending())).toBe(retry);
      expect(Boolean(sessionStorage.getItem(recoveryStorageKey))).toBe(retry);
      if (!retry) {
        expect(api.saleByKey).not.toHaveBeenCalled();
        expect(page.cart()).toHaveLength(1);
      }
    },
  );

  it('liberta o POS por descarte quando o servidor rejeitou a venda e a chave não existe', async () => {
    api.sell.mockReturnValue(
      throwError(
        () =>
          new HttpErrorResponse({
            status: 409,
            error: { code: 'DomainRule', title: 'O artigo está inativo.' },
          }),
      ),
    );
    const { fixture, page } = await start();
    page.add(page.tiles().articles[0]);
    await page.finish();
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const store = (fixture.componentInstance as unknown as { sales: { saleKey: string } }).sales;
    const keyBeforeDiscard = store.saleKey;

    expect(api.saleByKey).toHaveBeenCalledExactlyOnceWith(api.sell.mock.calls[0][1]);
    expect(page.pending()).not.toBeNull();
    expect(page.recoveryRejectedNotFound()).toBe(true);
    expect(page.frozen()).toBe(true);
    expect(saleButton(root, 'Repetir venda')).toBeDefined();
    expect(saleButton(root, 'Descartar tentativa')).toBeDefined();

    saleButton(root, 'Descartar tentativa')!.click();
    fixture.detectChanges();
    expect(page.confirmingDiscardMismatch()).toBe(true);
    expect(page.pending()).not.toBeNull();
    expect(sessionStorage.getItem(recoveryStorageKey)).toContain(api.sell.mock.calls[0][1]);

    saleButton(root, 'Confirmar descarte')!.click();
    fixture.detectChanges();

    expect(sessionStorage.getItem(recoveryStorageKey)).toBeNull();
    expect(sessionStorage.getItem(`${recoveryStorageKey}:reference`)).toBeNull();
    expect(page.pending()).toBeNull();
    expect(page.recoveryRejectedNotFound()).toBe(false);
    expect(page.confirmingDiscardMismatch()).toBe(false);
    expect(page.paymentError()).toBe('');
    expect(page.frozen()).toBe(false);
    expect(store.saleKey).not.toBe(keyBeforeDiscard);
    expect(api.sell).toHaveBeenCalledTimes(1);

    page.add(page.tiles().articles[1]);
    expect(page.cart()).toHaveLength(2);
    expect(page.frozen()).toBe(false);
  });

  it.each([0, 500])(
    'não oferece descarte quando o resultado da venda é incerto (HTTP %s) e a chave não existe',
    async (status) => {
      api.sell.mockReturnValue(throwError(() => new HttpErrorResponse({ status })));
      const { fixture, page } = await start();
      page.add(page.tiles().articles[0]);
      await page.finish();
      fixture.detectChanges();
      const root = fixture.nativeElement as HTMLElement;

      expect(page.pending()).not.toBeNull();
      expect(api.saleByKey).toHaveBeenCalledOnce();
      expect(page.recoveryRejectedNotFound()).toBe(false);
      expect(page.frozen()).toBe(true);
      expect(saleButton(root, 'Descartar tentativa')).toBeUndefined();
      expect(saleButton(root, 'Repetir venda')).toBeDefined();
    },
  );

  it('não oferece descarte quando a repetição é recusada por caixa fechado', async () => {
    const attempt = storeSale();
    api.sell.mockReturnValue(
      throwError(
        () =>
          new HttpErrorResponse({
            status: 409,
            error: {
              code: 'SalesCashDayClosed',
              title: 'O fecho de caixa de hoje já foi feito.',
            },
          }),
      ),
    );
    const { fixture, page } = await start();
    const root = fixture.nativeElement as HTMLElement;
    await page.finish();
    fixture.detectChanges();

    // A 409 lookup 404 only rules out this retry: the first request may still commit.
    expect(api.sell).toHaveBeenCalledExactlyOnceWith(attempt.body, attempt.key);
    expect(api.saleByKey).toHaveBeenCalledExactlyOnceWith(attempt.key);
    expect(page.pending()).not.toBeNull();
    expect(page.paymentError()).toContain('O fecho de caixa de hoje já foi feito.');
    expect(page.recoveryRejectedNotFound()).toBe(false);
    expect(page.frozen()).toBe(true);
    expect(saleButton(root, 'Repetir venda')).toBeDefined();
    expect(saleButton(root, 'Descartar tentativa')).toBeUndefined();
    expect(sessionStorage.getItem(recoveryStorageKey)).toBe(JSON.stringify(attempt));
  });

  it('esconde o descarte quando uma verificação posterior da mesma chave fica incerta', async () => {
    api.sell.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    const { fixture, page } = await start();
    page.add(page.tiles().articles[0]);
    await page.finish();
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;

    expect(page.recoveryRejectedNotFound()).toBe(true);
    expect(saleButton(root, 'Descartar tentativa')).toBeDefined();

    api.saleByKey.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 500 })));
    saleButton(root, 'Verificar')!.click();
    await settle(fixture);
    fixture.detectChanges();

    expect(page.recoveryRejectedNotFound()).toBe(false);
    expect(saleButton(root, 'Descartar tentativa')).toBeUndefined();
    expect(page.pending()).not.toBeNull();
    expect(sessionStorage.getItem(recoveryStorageKey)).not.toBeNull();
  });

  it('mantém o descarte elegível quando o Verificar manual volta a responder 404', async () => {
    api.sell.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    const { fixture, page } = await start();
    page.add(page.tiles().articles[0]);
    await page.finish();
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;

    expect(page.recoveryRejectedNotFound()).toBe(true);
    expect(saleButton(root, 'Descartar tentativa')).toBeDefined();

    await page.recover();
    fixture.detectChanges();

    expect(api.saleByKey).toHaveBeenCalledTimes(2);
    expect(page.recoveryRejectedNotFound()).toBe(true);
    expect(saleButton(root, 'Descartar tentativa')).toBeDefined();
    expect(page.pending()).not.toBeNull();
  });

  it('esconde o descarte e limpa a orientação quando a repetição é recusada', async () => {
    api.sell
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 409 })))
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 403 })));
    const { fixture, page } = await start();
    page.add(page.tiles().articles[0]);
    await page.finish();
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;

    expect(page.recoveryRejectedNotFound()).toBe(true);
    expect(page.recoveryNote()).toContain('descartar a tentativa');
    expect(saleButton(root, 'Descartar tentativa')).toBeDefined();

    saleButton(root, 'Repetir venda')!.click();
    await settle(fixture);
    fixture.detectChanges();

    expect(api.sell).toHaveBeenCalledTimes(2);
    expect(page.recoveryRejectedNotFound()).toBe(false);
    expect(page.recoveryNote()).toBe('');
    expect(page.paymentError()).toContain('Não tem permissão');
    expect(saleButton(root, 'Descartar tentativa')).toBeUndefined();
    expect(page.pending()).not.toBeNull();
  });

  it('verifica uma entrada ilegível pela chave recuperável e só liberta após encontrar a venda', async () => {
    const marker = JSON.stringify({ key: 'pending-key', body: { items: [] } });
    sessionStorage.setItem(recoveryStorageKey, marker);
    api.saleByKey
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 404 })))
      .mockReturnValueOnce(of(sold));
    const { fixture, page } = await start();
    const root = fixture.nativeElement as HTMLElement;
    saleButton(root, 'Verificar venda anterior')!.click();
    await settle(fixture);
    expect(sessionStorage.getItem(recoveryStorageKey)).toBe(marker);
    expect(saleButton(root, 'Finalizar')?.disabled).toBe(true);
    saleButton(root, 'Verificar venda anterior')!.click();
    await settle(fixture);
    expect(api.saleByKey.mock.calls).toEqual([['pending-key'], ['pending-key']]);
    expect(api.sell).not.toHaveBeenCalled();
    expect(page.ticket()).toEqual(sold);
    expect(sessionStorage.getItem(recoveryStorageKey)).toBeNull();
  });

  it('verifica pela referência separada quando o conteúdo ficou ilegível por completo', async () => {
    const attempt = storeSale();
    TestBed.inject(SaleRecoveryStore).save('operator', 'clinic', attempt);
    sessionStorage.setItem(recoveryStorageKey, '{');
    api.saleByKey.mockReturnValueOnce(of(sold));
    const { fixture, page } = await start();
    const root = fixture.nativeElement as HTMLElement;
    saleButton(root, 'Verificar venda anterior')!.click();
    await settle(fixture);
    expect(api.saleByKey).toHaveBeenCalledExactlyOnceWith(attempt.key);
    expect(api.sell).not.toHaveBeenCalled();
    expect(page.ticket()).toEqual(sold);
    expect(sessionStorage.getItem(recoveryStorageKey)).toBeNull();
    expect(sessionStorage.getItem(recoveryStorageKey + ':reference')).toBeNull();
  });

  it('mostra erro inline ao confirmar venda quando o contexto do gabinete está em falta (CX-08)', async () => {
    const { fixture, page } = await start();
    page.add(page.tiles().articles[0]);
    fixture.detectChanges();
    const openBtn = Array.from<HTMLButtonElement>(
      fixture.nativeElement.querySelectorAll('button'),
    ).find((b) => b.textContent?.trim() === 'Finalizar')!;
    openBtn.click();
    fixture.detectChanges();

    TestBed.inject(Session).user.set(null);
    saleButton(fixture.nativeElement.querySelector('dialog'), 'Confirmar venda')!.click();
    await settle(fixture);

    expect(api.sell).not.toHaveBeenCalled();
    expect(page.paymentError()).toContain('Não foi possível identificar o gabinete');
    expect(fixture.nativeElement.querySelector('dialog gf-alert')?.textContent).toContain(
      'Não foi possível identificar o gabinete',
    );
  });

  const recoveryStorageKey = 'gabineteflow.sale-recovery.v1:operator:clinic';

  function saleButton(root: ParentNode, label: string): HTMLButtonElement | undefined {
    return Array.from(root.querySelectorAll<HTMLButtonElement>('button')).find(
      (button) => button.textContent?.trim() === label,
    );
  }

  function storeSale(): SaleAttempt {
    const attempt: SaleAttempt = {
      key: 'pending-key',
      body: { method: 'Cash', patientId: null, items: [{ articleId: 'solto', quantity: 1 }] },
    };
    sessionStorage.setItem(recoveryStorageKey, JSON.stringify(attempt));
    return attempt;
  }

  it('keeps one sale intent if lookup returns 404 before the original sale commits', async () => {
    const attempt = storeSale();
    const lookup = new Subject<Sale>();
    api.saleByKey.mockReturnValueOnce(lookup).mockReturnValueOnce(of(sold));
    const { fixture, page } = await start();
    const root = fixture.nativeElement as HTMLElement;

    saleButton(root, 'Verificar')!.click();
    fixture.detectChanges();
    expect(saleButton(root, 'A verificar…')?.disabled).toBe(true);
    expect(saleButton(root, 'Descartar')).toBeUndefined();
    lookup.error(new HttpErrorResponse({ status: 404 }));
    await settle(fixture);

    expect(root.textContent).toContain(
      'A venda ainda não foi encontrada. Repita com a mesma chave',
    );
    expect(saleButton(root, 'Descartar')).toBeUndefined();
    expect(saleButton(root, 'Repetir venda')).toBeDefined();
    expect(sessionStorage.getItem(recoveryStorageKey)).toBe(JSON.stringify(attempt));
    expect(page.pending()).toEqual(attempt);

    // The original POST commits after the first lookup and before the next one.
    saleButton(root, 'Verificar')!.click();
    await settle(fixture);
    expect(api.sell).not.toHaveBeenCalled();
    expect(api.saleByKey.mock.calls).toEqual([[attempt.key], [attempt.key]]);
    expect(page.ticket()).toEqual(sold);
    expect(page.pending()).toBeNull();
    expect(sessionStorage.getItem(recoveryStorageKey)).toBeNull();
  });

  it.each([403, 409])(
    'shows an exterior refusal and preserves the original sale after retry returns %s',
    async (status) => {
      const attempt = storeSale();
      api.sell
        .mockReturnValueOnce(
          throwError(
            () =>
              new HttpErrorResponse({
                status,
                error: { code: 'DomainRule', title: 'Registo de venda recusado.' },
              }),
          ),
        )
        .mockReturnValueOnce(of(sold));
      const { fixture, page } = await start();
      const root = fixture.nativeElement as HTMLElement;
      saleButton(root, 'Repetir venda')!.click();
      await settle(fixture);

      expect(root.querySelector('dialog')).toBeNull();
      expect(root.querySelector('gf-alert [role="alert"]')?.textContent).toContain(
        'Registo de venda recusado.',
      );
      expect(saleButton(root, 'Tentar novamente')).toBeUndefined();
      expect(page.cart()).toHaveLength(1);
      expect(sessionStorage.getItem(recoveryStorageKey)).toBe(JSON.stringify(attempt));
      saleButton(root, 'Repetir venda')!.click();
      await settle(fixture);
      expect(api.sell.mock.calls).toEqual([
        [attempt.body, attempt.key],
        [attempt.body, attempt.key],
      ]);
      expect(page.ticket()).toEqual(sold);
    },
  );

  it('does not verify or resend a pending sale in another establishment', async () => {
    const attempt = storeSale();
    const { fixture } = await start();
    const root = fixture.nativeElement as HTMLElement;
    TestBed.inject(Session).selectEstablishment('elsewhere');
    saleButton(root, 'Verificar')!.click();
    await settle(fixture);
    saleButton(root, 'Repetir venda')!.click();
    await settle(fixture);
    expect(root.textContent).toContain('Volte ao gabinete da venda anterior');
    expect(api.saleByKey).not.toHaveBeenCalled();
    expect(api.sell).not.toHaveBeenCalled();
    expect(sessionStorage.getItem(recoveryStorageKey)).toBe(JSON.stringify(attempt));
  });

  it('blocks a new sale when its persisted intent is unreadable', async () => {
    sessionStorage.setItem(recoveryStorageKey, '{');
    const { fixture } = await start();
    const root = fixture.nativeElement as HTMLElement;
    expect(saleButton(root, 'Descartar')).toBeUndefined();
    expect(root.textContent).toContain('Contacte o suporte');
    const tile = Array.from(root.querySelectorAll<HTMLButtonElement>('button.sales-tile')).find(
      (item) => item.textContent?.includes('Artigo solto'),
    )!;
    expect(tile.disabled).toBe(true);
    tile.click();
    expect(saleButton(root, 'Finalizar')?.disabled).not.toBe(false);
    expect(api.sell).not.toHaveBeenCalled();
    expect(sessionStorage.getItem(recoveryStorageKey)).toBe('{');
  });

  it('desativa e mostra estado ocupado nos botões Verificar e Repetir venda (CX-10)', async () => {
    api.sell.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })));
    const { fixture, page } = await start();
    page.add(page.tiles().articles[0]);
    await page.finish();
    fixture.detectChanges();

    const lookupPending = new Subject<Sale>();
    api.saleByKey.mockReturnValueOnce(lookupPending);
    saleButton(fixture.nativeElement, 'Verificar')!.click();
    fixture.detectChanges();
    const verifyBtn = Array.from<HTMLButtonElement>(
      fixture.nativeElement.querySelectorAll('button'),
    ).find((b) => b.textContent?.includes('A verificar…'));
    expect(verifyBtn).toBeTruthy();
    expect(verifyBtn!.disabled).toBe(true);
    lookupPending.error(new HttpErrorResponse({ status: 404 }));
    await settle(fixture);

    const retryPending = new Subject<Sale>();
    api.sell.mockReturnValueOnce(retryPending);
    saleButton(fixture.nativeElement, 'Repetir venda')!.click();
    fixture.detectChanges();
    const retryBtn = Array.from<HTMLButtonElement>(
      fixture.nativeElement.querySelectorAll('button'),
    ).find((b) => b.textContent?.includes('A repetir…'));
    expect(retryBtn).toBeTruthy();
    expect(retryBtn!.disabled).toBe(true);
    retryPending.next(sold);
    retryPending.complete();
    await settle(fixture);
    expect(page.pending()).toBeNull();
  });

  it.each([
    ['912 345 678', '+351912345678', false],
    ['12345', '+35112345', true],
    ['+34612345678', '+34612345678', false],
  ])(
    'guarda o telemóvel %s com indicativo e avisa sem impedir a criação',
    async (value, phone, warns) => {
      api.createPatient.mockReturnValue(of({ id: 'new-client', name: 'Ana Teste', phone }));
      const { fixture } = await start();
      const root = fixture.nativeElement as HTMLElement;
      saleButton(root, 'Selecionar')!.click();
      fixture.detectChanges();
      saleButton(root, 'Novo cliente')!.click();
      fixture.detectChanges();
      await fixture.whenStable();
      const form = root.querySelector<HTMLFormElement>('gf-dialog form')!;
      const name = form.querySelector<HTMLInputElement>('[name="newPatientName"]')!;
      const mobile = form.querySelector<HTMLInputElement>('[name="newPatientPhone"]')!;
      expect(mobile.maxLength).toBe(20);
      name.value = 'Ana Teste';
      name.dispatchEvent(new Event('input'));
      mobile.value = value;
      mobile.dispatchEvent(new Event('input'));
      fixture.detectChanges();
      expect(mobile.getAttribute('aria-describedby')).toBe(
        warns ? 'new-patient-phone-warning' : null,
      );
      expect(form.textContent?.includes('os lembretes SMS podem falhar.')).toBe(warns);
      expect(form.querySelector<HTMLButtonElement>('[type="submit"]')?.disabled).toBe(false);
      form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
      await fixture.whenStable();
      fixture.detectChanges();
      expect(api.createPatient).toHaveBeenCalledWith(expect.objectContaining({ phone }));
      expect(root.querySelector('.sales-customer-name')?.textContent).toContain('Ana Teste');
    },
  );

  it('clears a stale patient error when reopening the customer dialog from catalog or payment', async () => {
    const { fixture } = await start();
    const root = fixture.nativeElement as HTMLElement;
    const component = fixture.componentInstance as unknown as {
      patientError: { (): string; set(value: string): void };
      add(article: Article): void;
      tiles(): { articles: Article[] };
    };
    component.patientError.set('Falha anterior ao procurar cliente.');
    fixture.detectChanges();

    saleButton(root, 'Selecionar')!.click();
    fixture.detectChanges();
    expect(component.patientError()).toBe('');
    expect(root.querySelector('dialog .alert[role="alert"]')).toBeNull();

    // Also clears when opened from the payment dialog.
    fixture.componentInstance['closePatientDialog']();
    component.add(component.tiles().articles[0]);
    component.patientError.set('Outro erro anterior.');
    fixture.detectChanges();
    saleButton(root, 'Finalizar')!.click();
    fixture.detectChanges();
    saleButton(root.querySelector('dialog')!, 'Indicar cliente')!.click();
    fixture.detectChanges();
    expect(component.patientError()).toBe('');
    expect(root.querySelectorAll('dialog .alert[role="alert"]').length).toBe(0);
  });

  it('highlights in-cart tiles with quantity badge, shows mobile checkout bar, and clears filters', async () => {
    const { fixture, page } = await start();
    const root = fixture.nativeElement as HTMLElement;

    page.selectFamily('a');
    fixture.detectChanges();
    const clearBtn = Array.from(root.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Limpar filtros'),
    );
    expect(clearBtn).toBeTruthy();
    clearBtn!.click();
    fixture.detectChanges();
    expect(fixture.componentInstance['selectedFamilyId']()).toBeNull();

    const tile = root.querySelector('button.sales-tile') as HTMLButtonElement;
    tile.click();
    tile.click();
    fixture.detectChanges();

    expect(tile.classList.contains('sales-tile-in-cart')).toBe(true);
    expect(tile.querySelector('.sales-tile-qty')?.textContent?.trim()).toBe('×2');
    expect(root.querySelector('.sales-mobile-bar')?.textContent).toContain('2 artigos');
  });

  it('preselects the client from ?cliente=<id> via patient-by-id API and strips the query param from history', async () => {
    api.patient.mockReturnValue(of(patient));
    const router = TestBed.inject(Router);
    const navigateSpy = vi.spyOn(router, 'navigate');
    const harness = await RouterTestingHarness.create('/vendas?cliente=p1');
    harness.detectChanges();
    await harness.fixture.whenStable();
    harness.detectChanges();

    expect(api.patient).toHaveBeenCalledWith('p1');
    expect(navigateSpy).toHaveBeenCalledWith(
      [],
      expect.objectContaining({
        queryParams: { cliente: null },
        queryParamsHandling: 'merge',
        replaceUrl: true,
      }),
    );
    expect(router.url).toBe('/vendas');
    const root = harness.routeNativeElement as HTMLElement;
    expect(root.querySelector('.sales-customer-name')?.textContent).toContain('Ana Silva');
  });

  it('ignores ?cliente=<id> with a short notice when a sale recovery is pending', async () => {
    const attempt: SaleAttempt = {
      key: 'pending-key-1',
      body: {
        method: 'Cash',
        patientId: null,
        items: [{ articleId: 'solto', quantity: 1 }],
      },
    };
    TestBed.inject(SaleRecoveryStore).save('operator', 'clinic', attempt);
    const router = TestBed.inject(Router);
    const harness = await RouterTestingHarness.create('/vendas?cliente=p1');
    harness.detectChanges();
    await harness.fixture.whenStable();
    harness.detectChanges();

    expect(api.patient).not.toHaveBeenCalled();
    expect(router.url).toBe('/vendas');
    const root = harness.routeNativeElement as HTMLElement;
    expect(root.querySelector('.sales-customer-name')?.textContent).toContain('Cliente final');
    expect(root.textContent).toContain('Existe uma venda por recuperar');
  });

  it('ignores ?cliente=<id> with a short notice when an open cart or selected client already exists', async () => {
    const other = { ...patient, id: 'p2', name: 'Bruno Costa' };
    api.patient.mockReturnValueOnce(of(patient));
    const router = TestBed.inject(Router);
    const harness = await RouterTestingHarness.create('/vendas?cliente=p1');
    harness.detectChanges();
    await harness.fixture.whenStable();
    harness.detectChanges();

    const root = harness.routeNativeElement as HTMLElement;
    root.querySelector<HTMLButtonElement>('button.sales-tile')!.click();
    harness.detectChanges();

    api.patient.mockClear();
    api.patient.mockReturnValueOnce(of(other));
    await router.navigateByUrl('/vendas?cliente=p2');
    harness.detectChanges();
    await harness.fixture.whenStable();
    harness.detectChanges();

    expect(api.patient).not.toHaveBeenCalled();
    expect(router.url).toBe('/vendas');
    expect(root.querySelector('.sales-customer-name')?.textContent).toContain('Ana Silva');
    expect(root.textContent).toContain('Já existe uma venda em curso');
  });

  it('does not overwrite an open cart created while the ?cliente=<id> lookup is still in flight', async () => {
    const pendingPatient = new Subject<typeof patient>();
    api.patient.mockReturnValue(pendingPatient);
    const harness = await RouterTestingHarness.create('/vendas?cliente=p1');
    harness.detectChanges();
    await harness.fixture.whenStable();
    harness.detectChanges();

    const root = harness.routeNativeElement as HTMLElement;
    root.querySelector<HTMLButtonElement>('button.sales-tile')!.click();
    harness.detectChanges();

    pendingPatient.next(patient);
    pendingPatient.complete();
    await harness.fixture.whenStable();
    harness.detectChanges();

    expect(root.querySelector('.sales-customer-name')?.textContent).toContain('Cliente final');
    expect(root.textContent).toContain('Já existe uma venda em curso');
  });

  it('keeps the same mobile basket bar in place while items are added, empty at first (UX-03)', async () => {
    const { fixture } = await start();
    const root = fixture.nativeElement as HTMLElement;
    const bar = root.querySelector('.sales-mobile-bar') as HTMLElement;
    const actions = () => Array.from(bar.querySelectorAll<HTMLButtonElement>('button'));

    expect(bar).not.toBeNull();
    expect(bar.textContent).toContain('Cesto vazio');
    expect(bar.textContent).toContain('0,00');
    expect(actions().length).toBe(2);
    expect(actions().every((button) => button.disabled)).toBe(true);

    root.querySelector<HTMLButtonElement>('button.sales-tile')!.click();
    fixture.detectChanges();

    expect(root.querySelector('.sales-mobile-bar')).toBe(bar);
    expect(bar.textContent).toContain('1 artigo');
    expect(bar.textContent).not.toContain('Cesto vazio');
    expect(bar.textContent).toContain('10,00');
    expect(actions().some((button) => button.disabled)).toBe(false);
  });

  it('names a restored unconfirmed sale in the mobile basket bar instead of «Cesto vazio» (UX-03)', async () => {
    // The sale's article is no longer in the catalogue, so the basket cannot be rebuilt.
    sessionStorage.setItem(
      recoveryStorageKey,
      JSON.stringify({
        key: 'pending-key',
        body: { method: 'Cash', patientId: null, items: [{ articleId: 'retirado', quantity: 1 }] },
      }),
    );
    const { fixture } = await start();
    const bar = (fixture.nativeElement as HTMLElement).querySelector('.sales-mobile-bar')!;
    const actions = Array.from(bar.querySelectorAll<HTMLButtonElement>('button'));

    expect(bar.textContent).toContain('Venda por confirmar');
    expect(bar.textContent).not.toContain('Cesto vazio');
    // The recovery path (charge again with the same key) must stay reachable.
    expect(actions.find((button) => button.textContent?.trim() === 'Cobrar')?.disabled).toBe(false);
  });

  it('toggles horizontal overflow cue classes on the category strip as it scrolls (UX-04)', async () => {
    const { fixture } = await start();
    const root = fixture.nativeElement as HTMLElement;
    const scroller = root.querySelector('.sales-chips[aria-label="Famílias"]') as HTMLElement;
    const wrapper = scroller.parentElement as HTMLElement;

    let scrollLeft = 0;
    let scrollWidth = 420;
    const clientWidth = 200;
    Object.defineProperty(scroller, 'clientWidth', { configurable: true, get: () => clientWidth });
    Object.defineProperty(scroller, 'scrollWidth', { configurable: true, get: () => scrollWidth });
    Object.defineProperty(scroller, 'scrollLeft', {
      configurable: true,
      get: () => scrollLeft,
      set: (value: number) => {
        scrollLeft = value;
      },
    });

    scroller.dispatchEvent(new Event('scroll'));
    expect(wrapper.classList.contains('sales-chips-overflow-start')).toBe(false);
    expect(wrapper.classList.contains('sales-chips-overflow-end')).toBe(true);

    scrollLeft = 100;
    scroller.dispatchEvent(new Event('scroll'));
    expect(wrapper.classList.contains('sales-chips-overflow-start')).toBe(true);
    expect(wrapper.classList.contains('sales-chips-overflow-end')).toBe(true);

    scrollLeft = 220;
    scroller.dispatchEvent(new Event('scroll'));
    expect(wrapper.classList.contains('sales-chips-overflow-start')).toBe(true);
    expect(wrapper.classList.contains('sales-chips-overflow-end')).toBe(false);

    scrollWidth = 200;
    scrollLeft = 0;
    scroller.dispatchEvent(new Event('scroll'));
    expect(wrapper.classList.contains('sales-chips-overflow-start')).toBe(false);
    expect(wrapper.classList.contains('sales-chips-overflow-end')).toBe(false);
  });
});
