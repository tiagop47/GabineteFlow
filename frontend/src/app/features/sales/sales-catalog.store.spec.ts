import { TestBed } from '@angular/core/testing';
import { Article, ArticleFamily } from '../../core/models';
import { NO_FAMILY_ID } from './sales-catalog';
import { SalesCatalogStore } from './sales-catalog.store';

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

describe('SalesCatalogStore', () => {
  let store: SalesCatalogStore;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [SalesCatalogStore] });
    store = TestBed.inject(SalesCatalogStore);
    store.families.set([family('a'), family('b', 'a'), family('vazia')]);
    store.articles.set([article('solto', 10), article('raiz', 8, 'a'), article('funda', 5, 'b')]);
  });

  it('filters by root family including descendants and by the no-family sentinel', () => {
    expect(store.tiles().articles.map((x) => x.id)).toEqual(['solto', 'raiz', 'funda']);
    expect(store.rootFamilies().map((x) => x.id)).toEqual(['a']);

    store.selectFamily('a');
    expect(store.tiles().articles.map((x) => x.id)).toEqual(['raiz', 'funda']);
    expect(store.subfamilyFilter()?.children.map((x) => x.id)).toEqual(['b']);

    store.selectFamily('b');
    expect(store.tiles().articles.map((x) => x.id)).toEqual(['funda']);
    expect(store.selectedRootFamilyId()).toBe('a');

    store.selectFamily(NO_FAMILY_ID);
    expect(store.tiles().articles.map((x) => x.id)).toEqual(['solto']);

    store.selectFamily('a');
    store.selectFamily('a');
    expect(store.selectedFamilyId()).toBeNull();
    expect(store.tiles().articles).toHaveLength(3);
  });

  it('searches across families ignoring accents and the active family filter', () => {
    store.articles.set([{ ...article('m', 2, 'b'), name: 'Máscara Facial' }]);
    store.selectFamily('a');
    store.search.set('solto');
    expect(store.tiles().articles).toEqual([]);
    store.changeSearch('mascara');
    expect(store.tiles().articles.map((x) => x.id)).toEqual(['m']);
    store.clearFilters();
    expect(store.hasActiveFilters()).toBe(false);
    expect(store.selectedKind()).toBe('all');
    expect(store.selectedFamilyId()).toBeNull();
  });

  it('filters by kind only when both kinds exist', () => {
    expect(store.hasMultipleKinds()).toBe(false);
    store.articles.set([article('prod', 10), { ...article('serv', 30), kind: 'Service' }]);
    expect(store.hasMultipleKinds()).toBe(true);
    store.selectKind('Service');
    expect(store.tiles().articles.map((x) => x.id)).toEqual(['serv']);
    store.selectKind('all');
    expect(store.tiles().articles).toHaveLength(2);
  });

  it('pages the filtered tiles and clamps the page when the list shrinks', () => {
    store.articles.set(Array.from({ length: 30 }, (_, i) => article(`a${i}`, 1)));
    store.goToPage(2);
    expect(store.page()).toBe(2);
    expect(store.pageTiles().articles).toHaveLength(6);
    expect(store.tileCount()).toBe(30);

    store.changeSearch('a1');
    expect(store.page()).toBe(1);
    store.goToPage(9);
    expect(store.page()).toBeLessThanOrEqual(Math.ceil(store.tileCount() / store.pageSize()));
    expect(store.pageTiles().articles.length).toBeGreaterThan(0);
  });

  it('resolves family names for cart lines and unknown ids', () => {
    expect(store.familyName('a')).toBe('Família a');
    expect(store.familyName('missing')).toBeNull();
    expect(store.familyName(null)).toBeNull();
    expect(store.familyName()).toBeNull();
  });
});
