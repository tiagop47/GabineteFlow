import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { Article, ArticleFamily, Sale } from '../../core/models';
import { Sales } from './sales';
import { SessionPackTemplate, SessionPacksApi } from './session-packs-api';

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
  lines: [],
};

describe('Sales', () => {
  const api = {
    articles: vi.fn(),
    articleFamilies: vi.fn(),
    patients: vi.fn(),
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
        provideRouter([]),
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
    tiles(): { families: ArticleFamily[]; articles: Article[] };
    open(family: ArticleFamily): void;
    back(): void;
    add(article: Article): void;
    setQuantity(line: unknown, quantity: number): void;
    cart(): { article: Article; quantity: number }[];
    total(): number;
    search: { set(value: string): void };
    pageTiles(): { families: ArticleFamily[]; articles: Article[] };
    page(): number;
    pageSize(): number;
    tileCount(): number;
    goToPage(page: number): void;
    changeSearch(text: string): void;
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
  }

  it('navigates families, hides empty ones and never offers unsellable articles', async () => {
    const { page } = await start();
    expect(page.tiles().families.map((x) => x.id)).toEqual(['a']);
    expect(page.tiles().articles.map((x) => x.id)).toEqual(['solto']);

    page.open(page.tiles().families[0]);
    expect(page.tiles().families.map((x) => x.id)).toEqual(['b']);
    page.open(page.tiles().families[0]);
    expect(page.tiles().articles.map((x) => x.id)).toEqual(['funda']);
    page.back();
    expect(page.tiles().families.map((x) => x.id)).toEqual(['b']);
  });

  it('searches across families, ignoring accents', async () => {
    api.articles.mockReturnValue(
      of([{ ...article('m', 2, 'b'), name: 'Máscara Facial' }, article('solto', 10)]),
    );
    const { page } = await start();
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
    api.articles.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })));
    const { fixture } = await start();
    await settle(fixture);
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('gf-alert [role="alert"]')).not.toBeNull();
    expect(element.querySelector('gf-empty-state')).toBeNull();
    const retry = Array.from(element.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Tentar novamente'),
    )!;
    retry.click();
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
    const shown = (page: Page) => [
      ...page.pageTiles().families.map((x) => x.id),
      ...page.pageTiles().articles.map((x) => x.id),
    ];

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

    it('goes through every tile once, families first, across pages', async () => {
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
      expect(seen[0]).toBe('a');
      expect(seen).toHaveLength(page.tileCount());
      expect(new Set(seen).size).toBe(page.tileCount());
    });

    it('keeps room for the back tile and returns to the page that was left', async () => {
      api.articleFamilies.mockReturnValue(
        of(Array.from({ length: 10 }, (_, i) => family(`f${i}`))),
      );
      api.articles.mockReturnValue(
        of([...Array.from({ length: 10 }, (_, i) => article(`x${i}`, 1, `f${i}`))]),
      );
      screen(true);
      const { page } = await start();
      page.goToPage(2);
      page.open(page.pageTiles().families[0]);
      expect(page.page()).toBe(1);
      expect(page.pageSize()).toBe(7);
      page.back();
      expect(page.page()).toBe(2);
      expect(page.pageSize()).toBe(8);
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
    expect(basket.textContent).toContain('Selecione um paciente para vender um pack de sessões.');

    await page.finish();
    expect(api.sell).not.toHaveBeenCalled();

    page.choosePatient(patient);
    fixture.detectChanges();
    await page.finish();
    expect(api.sell).toHaveBeenCalledOnce();
    expect(api.sell.mock.calls[0][0].patientId).toBe('p1');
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
    const select = dialog.querySelector('select')!;
    select.value = 'Card';
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    await page.finish();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('dialog')).toBe(dialog);
    expect(dialog.querySelector('gf-alert')?.textContent?.trim()).toBeTruthy();
    expect(select.value).toBe('Card');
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
    expect(fixture.nativeElement.querySelector('dialog select').value).toBe('Card');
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

  it('releases the frozen intention when a 409 sale was not written, so the patient can be fixed', async () => {
    packs.templates.mockReturnValue(of([packTemplate('solto', 5)]));
    api.sell.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    const { page } = await start();
    page.add(page.tiles().articles[0]);
    page.choosePatient(patient);
    await page.finish();
    expect(api.saleByKey).toHaveBeenCalledWith(api.sell.mock.calls[0][1]);
    expect(page.pending()).toBeNull();

    // The basket and patient are editable again: a corrected sale uses a fresh key.
    page.choosePatient(null);
    page.choosePatient(patient);
    api.sell.mockReturnValue(of(sold));
    await page.finish();
    expect(api.sell).toHaveBeenCalledTimes(2);
    expect(api.sell.mock.calls[1][0].patientId).toBe('p1');
    expect(api.sell.mock.calls[1][1]).not.toBe(api.sell.mock.calls[0][1]);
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

  it('impede descartar a recuperação enquanto finish() está em voo', async () => {
    const response = new Subject<Sale>();
    api.sell.mockReturnValue(response);
    const { page } = await start();
    page.add(page.tiles().articles[0]);
    const inFlight = page.finish();
    const pendingBefore = page.pending();
    expect(pendingBefore).not.toBeNull();

    (page as unknown as { discardRecovery(): void }).discardRecovery();
    expect(page.pending()).toEqual(pendingBefore);

    response.next(sold);
    response.complete();
    await inFlight;
    expect(page.pending()).toBeNull();
  });
});
