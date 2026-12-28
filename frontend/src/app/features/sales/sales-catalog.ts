import { Article, ArticleFamily, ArticleKind } from '../../core/models';

export interface CartLine {
  article: Article;
  quantity: number;
}

export const NO_FAMILY_ID = '__none__';

export const plainText = (text: string): string =>
  text.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();

export function buildFamiliesWithStock(
  articles: readonly Article[],
  byId: ReadonlyMap<string, ArticleFamily>,
): Set<string> {
  const shown = new Set<string>();
  for (const article of articles) {
    let current = article.familyId ?? null;
    const visited = new Set<string>();
    while (current && !visited.has(current)) {
      visited.add(current);
      const family = byId.get(current);
      if (!family || !family.active) break;
      shown.add(current);
      current = family.parentId ?? null;
    }
  }
  return shown;
}

export function buildChildrenByParent(
  families: readonly ArticleFamily[],
  withStock: ReadonlySet<string>,
): Map<string | null, ArticleFamily[]> {
  const map = new Map<string | null, ArticleFamily[]>();
  const sorted = [...families]
    .filter((family) => family.active && withStock.has(family.id))
    .sort((a, b) => a.sortOrder - b.sortOrder || a.name.localeCompare(b.name, 'pt-PT'));
  for (const family of sorted) {
    const parentId = family.parentId && withStock.has(family.parentId) ? family.parentId : null;
    const list = map.get(parentId) ?? [];
    list.push(family);
    map.set(parentId, list);
  }
  return map;
}

export function buildDescendantsByFamily(
  families: readonly ArticleFamily[],
  withStock: ReadonlySet<string>,
  children: ReadonlyMap<string | null, ArticleFamily[]>,
): Map<string, Set<string>> {
  const result = new Map<string, Set<string>>();
  const collect = (id: string, visited: Set<string>): Set<string> => {
    const cached = result.get(id);
    if (cached) return cached;
    const set = new Set<string>([id]);
    if (visited.has(id)) return set;
    visited.add(id);
    for (const child of children.get(id) ?? []) {
      for (const desc of collect(child.id, visited)) {
        set.add(desc);
      }
    }
    result.set(id, set);
    return set;
  };
  for (const family of families) {
    if (family.active && withStock.has(family.id)) {
      collect(family.id, new Set<string>());
    }
  }
  return result;
}

export function buildSelectedFamilyBranch(
  selected: string | null,
  byId: ReadonlyMap<string, ArticleFamily>,
): ArticleFamily[] {
  if (!selected || selected === NO_FAMILY_ID) return [];
  const branch: ArticleFamily[] = [];
  let current: string | null = selected;
  const visited = new Set<string>();
  while (current && !visited.has(current)) {
    visited.add(current);
    const family = byId.get(current);
    if (!family || !family.active) break;
    branch.unshift(family);
    current = family.parentId ?? null;
  }
  return branch;
}

export function resolveSubfamilyFilter(
  branch: readonly ArticleFamily[],
  childrenMap: ReadonlyMap<string | null, ArticleFamily[]>,
): { parent: ArticleFamily; children: ArticleFamily[] } | null {
  if (!branch.length) return null;
  const current = branch[branch.length - 1];
  const directChildren = childrenMap.get(current.id) ?? [];
  if (directChildren.length > 0) {
    return { parent: current, children: directChildren };
  }
  if (branch.length >= 2) {
    const parent = branch[branch.length - 2];
    const siblings = childrenMap.get(parent.id) ?? [];
    if (siblings.length > 0) {
      return { parent, children: siblings };
    }
  }
  return null;
}

export function hasMultipleArticleKinds(articles: readonly Article[]): boolean {
  let hasService = false;
  let hasProduct = false;
  for (const article of articles) {
    if (article.kind === 'Service') hasService = true;
    else if (article.kind === 'Product') hasProduct = true;
    if (hasService && hasProduct) return true;
  }
  return false;
}

export function filterSalesArticles(
  articles: readonly Article[],
  search: string,
  kind: 'all' | ArticleKind,
  familyId: string | null,
  descendantsByFamily: ReadonlyMap<string, Set<string>>,
): Article[] {
  const query = plainText(search.trim());
  if (query) {
    return articles.filter((x) => plainText(`${x.name} ${x.code ?? ''}`).includes(query));
  }
  const descendants =
    familyId && familyId !== NO_FAMILY_ID ? descendantsByFamily.get(familyId) : null;
  return articles.filter((article) => {
    if (kind !== 'all' && article.kind !== kind) return false;
    if (familyId === NO_FAMILY_ID) return !article.familyId;
    if (descendants) return !!article.familyId && descendants.has(article.familyId);
    return true;
  });
}
