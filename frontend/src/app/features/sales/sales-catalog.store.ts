import { Injectable, computed, signal } from '@angular/core';
import { Article, ArticleFamily, ArticleKind } from '../../core/models';
import { compactScreen } from '../../shared/paged';
import {
  NO_FAMILY_ID,
  buildChildrenByParent,
  buildDescendantsByFamily,
  buildFamiliesWithStock,
  buildSelectedFamilyBranch,
  filterSalesArticles,
  hasMultipleArticleKinds,
  resolveSubfamilyFilter,
} from './sales-catalog';

// Few enough on a phone to stay within a screen or two, above the basket.
const TILES_PER_PAGE_COMPACT = 8;
const TILES_PER_PAGE_WIDE = 24;

/**
 * Catalog browsing state for the POS: the loaded families and articles plus the
 * search, family/kind filters and the clamped tile paging derived from them.
 */
@Injectable()
export class SalesCatalogStore {
  readonly articles = signal<Article[]>([]);
  readonly families = signal<ArticleFamily[]>([]);
  readonly search = signal('');
  // null shows everything; the noFamilyId sentinel groups articles without a family.
  readonly selectedFamilyId = signal<string | null>(null);
  readonly selectedKind = signal<'all' | ArticleKind>('all');
  readonly noFamilyId = NO_FAMILY_ID;

  private readonly compact = compactScreen();
  private readonly requestedPage = signal(1);

  readonly hasActiveFilters = computed(
    () => this.selectedKind() !== 'all' || this.selectedFamilyId() !== null,
  );

  private readonly familyById = computed(
    () => new Map(this.families().map((family) => [family.id, family])),
  );

  private readonly familiesWithStock = computed(() =>
    buildFamiliesWithStock(this.articles(), this.familyById()),
  );

  private readonly childrenByParent = computed(() =>
    buildChildrenByParent(this.families(), this.familiesWithStock()),
  );

  private readonly descendantsByFamily = computed(() =>
    buildDescendantsByFamily(this.families(), this.familiesWithStock(), this.childrenByParent()),
  );

  readonly rootFamilies = computed(() => this.childrenByParent().get(null) ?? []);

  readonly hasUnassignedArticles = computed(() =>
    this.articles().some((article) => !article.familyId),
  );

  readonly showFamilyChips = computed(() => this.rootFamilies().length > 0);

  readonly hasMultipleKinds = computed(() => hasMultipleArticleKinds(this.articles()));

  private readonly selectedFamilyBranch = computed(() =>
    buildSelectedFamilyBranch(this.selectedFamilyId(), this.familyById()),
  );

  readonly selectedRootFamilyId = computed(() => this.selectedFamilyBranch()[0]?.id ?? null);

  readonly subfamilyFilter = computed(() =>
    resolveSubfamilyFilter(this.selectedFamilyBranch(), this.childrenByParent()),
  );

  readonly filteredArticles = computed(() =>
    filterSalesArticles(
      this.articles(),
      this.search(),
      this.selectedKind(),
      this.selectedFamilyId(),
      this.descendantsByFamily(),
    ),
  );

  readonly tiles = computed(() => ({
    articles: this.filteredArticles(),
  }));

  readonly pageSize = computed(() =>
    this.compact() ? TILES_PER_PAGE_COMPACT : TILES_PER_PAGE_WIDE,
  );
  readonly tileCount = computed(() => this.filteredArticles().length);
  // Clamped: resizing the window or a smaller catalog must never leave an empty page.
  readonly page = computed(() =>
    Math.min(this.requestedPage(), Math.max(1, Math.ceil(this.tileCount() / this.pageSize()))),
  );
  readonly pageTiles = computed(() => {
    const articles = this.filteredArticles();
    const start = (this.page() - 1) * this.pageSize();
    return {
      articles: articles.slice(start, start + this.pageSize()),
    };
  });

  goToPage(page: number): void {
    this.requestedPage.set(page);
  }

  changeSearch(text: string): void {
    this.search.set(text);
    this.requestedPage.set(1);
  }

  selectFamily(familyId: string | null): string | null {
    const next = familyId !== null && this.selectedFamilyId() === familyId ? null : familyId;
    this.selectedFamilyId.set(next);
    this.requestedPage.set(1);
    return next;
  }

  selectKind(kind: 'all' | ArticleKind): void {
    this.selectedKind.set(kind);
    this.requestedPage.set(1);
  }

  clearFilters(): void {
    this.selectedKind.set('all');
    this.selectedFamilyId.set(null);
    this.requestedPage.set(1);
  }

  familyName(familyId?: string | null): string | null {
    if (!familyId) return null;
    return this.familyById().get(familyId)?.name ?? null;
  }
}
