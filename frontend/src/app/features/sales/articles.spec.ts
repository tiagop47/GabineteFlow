import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Article } from '../../core/models';
import { Articles } from './articles';

const article: Article = {
  id: 'a',
  version: 3,
  code: null,
  name: 'Creme',
  kind: 'Product',
  price: 10,
  taxRate: 23,
  familyId: null,
  active: true,
  sellable: true,
  fromXd: false,
};

describe('Articles', () => {
  const api = {
    articles: vi.fn(),
    articleFamilies: vi.fn(),
    capabilities: vi.fn(),
    createArticle: vi.fn(),
    updateArticle: vi.fn(),
    importXdArticles: vi.fn(),
  };

  beforeEach(() => {
    vi.resetAllMocks();
    api.articles.mockReturnValue(of([article]));
    api.articleFamilies.mockReturnValue(of([]));
    api.capabilities.mockReturnValue(of({ customerRead: false }));
    TestBed.configureTestingModule({
      imports: [Articles],
      providers: [provideRouter([]), { provide: ClinicApi, useValue: api }],
    });
  });

  async function start() {
    const fixture = TestBed.createComponent(Articles);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    return fixture;
  }

  it('works without XD: no import button, and the catalog still loads', async () => {
    const fixture = await start();
    expect(fixture.nativeElement.textContent).toContain('Creme');
    expect(fixture.nativeElement.textContent).not.toContain('Importar do XD');
  });

  it('offers the import when the XD is available', async () => {
    api.capabilities.mockReturnValue(of({ customerRead: true }));
    const fixture = await start();
    expect(fixture.nativeElement.textContent).toContain('Importar do XD');
  });

  it('keeps the catalog visible when capabilities cannot be read', async () => {
    api.capabilities.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    const fixture = await start();
    expect(fixture.nativeElement.textContent).toContain('Creme');
  });

  it('finds articles across pages, ignoring accents, and goes back to the first page', async () => {
    const many = Array.from({ length: 25 }, (_, i) => ({
      ...article,
      id: `a${i}`,
      name: i === 24 ? 'Máscara facial' : `Creme ${i}`,
    }));
    api.articles.mockReturnValue(of(many));
    const fixture = await start();
    const page = fixture.componentInstance as unknown as {
      articleSearch: { set(value: string): void };
      articlePages: { go(page: number): void; page(): number; items(): Article[] };
    };
    page.articlePages.go(2);
    page.articleSearch.set('mascara');
    fixture.detectChanges();
    await fixture.whenStable();
    expect(page.articlePages.page()).toBe(1);
    expect(page.articlePages.items().map((x) => x.id)).toEqual(['a24']);
  });

  it('sends the version it read when editing', async () => {
    api.updateArticle.mockReturnValue(of(article));
    const fixture = await start();
    const page = fixture.componentInstance as unknown as {
      openForm(article: Article | null): void;
      save(): Promise<void>;
    };
    page.openForm(article);
    await page.save();
    expect(api.updateArticle.mock.calls[0][1].version).toBe(3);
  });
});
