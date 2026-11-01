import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { Article, ArticleFamily, Sale } from '../../core/models';
import { Sales } from './sales';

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
    workspace: vi.fn(),
    cashOpening: vi.fn(),
  };

  beforeEach(() => {
    vi.resetAllMocks();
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
    TestBed.configureTestingModule({
      imports: [Sales],
      providers: [provideRouter([]), Session, { provide: ClinicApi, useValue: api }],
    });
  });

  async function start() {
    const fixture = TestBed.createComponent(Sales);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return { fixture, page: fixture.componentInstance as unknown as Page };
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
    finish(): Promise<void>;
    error(): string;
    ticket(): Sale | null;
    saleKey: string;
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

  it('retries a failed sale with the same key, and a changed basket with a new one', async () => {
    api.sell.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 0 })));
    const { page } = await start();
    const item = page.tiles().articles[0];
    page.add(item);
    await page.finish();
    await page.finish();
    expect(api.sell.mock.calls[0][1]).toBe(api.sell.mock.calls[1][1]);
    expect(page.cart().length).toBe(1);
    expect(page.error()).not.toBe('');

    page.add(item);
    await page.finish();
    expect(api.sell.mock.calls[2][1]).not.toBe(api.sell.mock.calls[0][1]);
  });
});
