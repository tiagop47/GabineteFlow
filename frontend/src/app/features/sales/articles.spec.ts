import { TestBed } from '@angular/core/testing';
import { FormGroup } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Article } from '../../core/models';
import { Articles } from './articles';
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

const packTemplate: SessionPackTemplate = {
  id: 't1',
  articleId: 'a',
  articleName: 'Creme',
  serviceId: null,
  serviceName: null,
  sessionCount: 10,
  validityDays: 30,
  active: true,
  version: 2,
};

describe('Articles', () => {
  const api = {
    articles: vi.fn(),
    articleFamilies: vi.fn(),
    capabilities: vi.fn(),
    services: vi.fn(),
    createArticle: vi.fn(),
    updateArticle: vi.fn(),
    setArticleActive: vi.fn(),
    deactivateArticleFamily: vi.fn(),
    importXdArticles: vi.fn(),
  };
  const packs = { templates: vi.fn(), createTemplate: vi.fn(), updateTemplate: vi.fn() };

  beforeEach(() => {
    vi.resetAllMocks();
    api.articles.mockReturnValue(of([article]));
    api.articleFamilies.mockReturnValue(of([]));
    api.capabilities.mockReturnValue(of({ customerRead: false }));
    api.services.mockReturnValue(of([]));
    packs.templates.mockReturnValue(of([]));
    TestBed.configureTestingModule({
      imports: [Articles],
      providers: [
        provideRouter([]),
        { provide: ClinicApi, useValue: api },
        { provide: SessionPacksApi, useValue: packs },
      ],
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

  it('uses the latest article version only after explicit confirmation of the preserved draft', async () => {
    const fresh = { ...article, version: 5, name: 'Nome do servidor', price: 29 };
    api.articles.mockReturnValueOnce(of([article])).mockReturnValue(of([fresh]));
    api.updateArticle
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 412 })))
      .mockReturnValueOnce(of({ ...fresh, version: 6 }));
    const fixture = await start();
    const page = fixture.componentInstance;
    const html = fixture.nativeElement as HTMLElement;
    page['openForm'](article);
    page['form'].patchValue({ name: 'Rascunho', price: 16 });
    await page['save']();
    fixture.detectChanges();

    expect(page['form'].getRawValue()).toMatchObject({ name: 'Rascunho', price: 16 });
    expect(html.querySelector('gf-dialog gf-alert')?.textContent).toContain(fresh.name);
    await page['save']();
    expect(api.updateArticle).toHaveBeenCalledTimes(1);

    Array.from(html.querySelectorAll('button'))
      .find((button) => button.textContent?.includes('Confirmar e guardar rascunho'))!
      .click();
    await fixture.whenStable();
    expect(api.updateArticle).toHaveBeenLastCalledWith(
      article.id,
      expect.objectContaining({ name: 'Rascunho', price: 16, version: 5 }),
    );
  });

  it('reloads the active state and row version after a toggle conflict', async () => {
    const fresh = { ...article, active: false, sellable: false, version: 5 };
    api.articles.mockReturnValueOnce(of([article])).mockReturnValue(of([fresh]));
    api.setArticleActive.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 412 })));
    const fixture = await start();
    const page = fixture.componentInstance;
    await page['setActive'](article, false);
    fixture.detectChanges();

    expect(page['articles']()).toEqual([fresh]);
    expect(fixture.nativeElement.textContent).toContain('Confira o estado atualizado');
    expect(api.setArticleActive).toHaveBeenCalledTimes(1);
  });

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

  it('shows an empty catalogue, and a search without results, as empty states', async () => {
    api.articles.mockReturnValue(of([]));
    const empty = await start();
    expect(
      (empty.nativeElement as HTMLElement).querySelector(
        '[aria-labelledby="articles-heading"] gf-empty-state',
      )?.textContent,
    ).toContain('Ainda não há artigos');

    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      imports: [Articles],
      providers: [provideRouter([]), { provide: ClinicApi, useValue: api }],
    });
    api.articles.mockReturnValue(of([article]));
    const fixture = await start();
    (
      fixture.componentInstance as unknown as { articleSearch: { set(value: string): void } }
    ).articleSearch.set('inexistente');
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(
      element.querySelector('[aria-labelledby="articles-heading"] gf-empty-state')?.textContent,
    ).toContain('Nenhum artigo encontrado');
    expect(element.querySelector('table')).toBeNull();
  });

  it('shows a load failure as a danger alert instead of an empty catalogue', async () => {
    api.articles.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    const fixture = await start();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('gf-alert [role="alert"]')).not.toBeNull();
    expect(element.textContent).not.toContain('Ainda não há artigos');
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

  it('shows the skeleton only on the first load and keeps the table with aria-busy on reload after saving', async () => {
    const initialArticles = new Subject<Article[]>();
    api.articles.mockReturnValueOnce(initialArticles);
    const fixture = TestBed.createComponent(Articles);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('gf-skeleton')).not.toBeNull();
    expect(element.querySelector('table')).toBeNull();

    initialArticles.next([article]);
    initialArticles.complete();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    expect(element.querySelector('gf-skeleton')).toBeNull();
    expect(element.querySelector('table')?.textContent).toContain('Creme');

    const reloadArticles = new Subject<Article[]>();
    const updated = { ...article, version: 4, name: 'Creme hidratante' };
    api.updateArticle.mockReturnValue(of(updated));
    api.articles.mockReturnValueOnce(reloadArticles);
    const page = fixture.componentInstance as unknown as {
      openForm(article: Article | null): void;
      save(): Promise<void>;
    };
    page.openForm(article);
    const saving = page.save();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();

    expect(element.querySelector('gf-skeleton')).toBeNull();
    expect(element.querySelector('table')?.textContent).toContain('Creme');
    expect(element.querySelectorAll('section[aria-busy="true"]').length).toBe(3);

    reloadArticles.next([updated]);
    reloadArticles.complete();
    await saving;
    fixture.detectChanges();

    expect(element.querySelectorAll('section[aria-busy="true"]').length).toBe(0);
    expect(element.querySelector('table')?.textContent).toContain('Creme hidratante');
  });

  it.each([null, article])(
    'keeps submission errors inside the article dialog (%s)',
    async (editing) => {
      const fail = throwError(() => new HttpErrorResponse({ status: 503 }));
      api.createArticle.mockReturnValue(fail);
      api.updateArticle.mockReturnValue(fail);
      const fixture = await start();
      const page = fixture.componentInstance as unknown as {
        openForm(article: Article | null): void;
        save(): Promise<void>;
        form: FormGroup;
        error: { (): string; set(value: string): void };
        notice: { (): string; set(value: string): void };
      };
      page.error.set('Aviso anterior da página');
      page.notice.set('Importação anterior concluída');
      page.openForm(editing);
      page.form.setValue({
        name: 'Artigo de teste',
        code: 'TESTE',
        price: 12.5,
        taxRate: 6,
        kind: 'Service',
        familyId: '',
      });
      fixture.detectChanges();
      const values = page.form.getRawValue();
      const dialog = fixture.nativeElement.querySelector('dialog') as HTMLDialogElement;
      await page.save();
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('dialog')).toBe(dialog);
      expect(dialog.querySelector('gf-alert')?.textContent?.trim()).toBeTruthy();
      expect(page.form.getRawValue()).toEqual(values);
      expect(dialog.querySelector<HTMLInputElement>('[formControlName="name"]')?.value).toBe(
        values['name'],
      );
      expect(page.error()).toBe('Aviso anterior da página');
      expect(page.notice()).toBe('Importação anterior concluída');
      await page.save();
      const calls = editing ? api.updateArticle.mock.calls : api.createArticle.mock.calls;
      expect(calls[1]).toEqual(calls[0]);
      const cancel = Array.from(dialog.querySelectorAll('button')).find(
        (button) => button.textContent?.trim() === 'Cancelar',
      )!;
      cancel.click();
      fixture.detectChanges();
      page.openForm(editing);
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('dialog gf-alert')).toBeNull();
      expect(page.error()).toBe('Aviso anterior da página');
      expect(page.notice()).toBe('Importação anterior concluída');
    },
  );

  it('lists session pack templates with sessions, service and validity', async () => {
    packs.templates.mockReturnValue(of([packTemplate]));
    const fixture = await start();
    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text).toContain('Packs de sessões');
    expect(text).toContain('10 sessões');
    expect(text).toContain('Qualquer serviço');
    expect(text).toContain('30 dias');
    expect(text).toContain('Ativo');
  });

  it('creates a pack template over a local article', async () => {
    packs.createTemplate.mockReturnValue(of(packTemplate));
    const fixture = await start();
    const page = fixture.componentInstance as unknown as {
      openPackForm(template: SessionPackTemplate | null): void;
      savePack(): Promise<void>;
      packForm: FormGroup;
    };
    page.openPackForm(null);
    page.packForm.setValue({
      articleId: 'a',
      sessionCount: 8,
      serviceId: '',
      validityDays: null,
      active: true,
    });
    await page.savePack();
    expect(packs.createTemplate).toHaveBeenCalledWith({
      articleId: 'a',
      serviceId: null,
      sessionCount: 8,
      validityDays: null,
    });
  });

  it('updates an existing pack template with its version', async () => {
    packs.templates.mockReturnValue(of([packTemplate]));
    packs.updateTemplate.mockReturnValue(of({ ...packTemplate, sessionCount: 12 }));
    const fixture = await start();
    const page = fixture.componentInstance as unknown as {
      openPackForm(template: SessionPackTemplate | null): void;
      savePack(): Promise<void>;
      packForm: FormGroup;
    };
    page.openPackForm(packTemplate);
    page.packForm.setValue({
      articleId: 'a',
      sessionCount: 12,
      serviceId: 's1',
      validityDays: 60,
      active: false,
    });
    await page.savePack();
    expect(packs.updateTemplate).toHaveBeenCalledWith('t1', {
      serviceId: 's1',
      sessionCount: 12,
      validityDays: 60,
      active: false,
      version: 2,
    });
  });

  it('keeps the catalog usable but shows an error with retry when the packs endpoints fail', async () => {
    packs.templates.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    const fixture = await start();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('Creme');
    const section = element.querySelector('[aria-labelledby="packs-heading"]') as HTMLElement;
    expect(section.textContent).toContain('Não foi possível carregar os packs de sessões');
    expect(section.textContent).not.toContain('Ainda não há packs de sessões');
    // Without the template list, articles already templated are unknown: no new pack.
    expect(section.textContent).not.toContain('Novo pack');

    packs.templates.mockReturnValue(of([packTemplate]));
    const retry = Array.from(section.querySelectorAll('button')).find((button) =>
      button.textContent?.includes('Tentar novamente'),
    )!;
    retry.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(section.textContent).toContain('10 sessões');
    expect(section.textContent).toContain('Novo pack');
  });

  it('rejects fractional sessions and validity days in the pack form', async () => {
    const fixture = await start();
    const page = fixture.componentInstance as unknown as {
      openPackForm(template: SessionPackTemplate | null): void;
      savePack(): Promise<void>;
      packForm: FormGroup;
    };
    page.openPackForm(null);
    page.packForm.setValue({
      articleId: 'a',
      sessionCount: 1.5,
      serviceId: '',
      validityDays: 2.5,
      active: true,
    });
    expect(page.packForm.invalid).toBe(true);
    await page.savePack();
    expect(packs.createTemplate).not.toHaveBeenCalled();

    page.packForm.patchValue({ sessionCount: 8, validityDays: 30 });
    expect(page.packForm.valid).toBe(true);
    await page.savePack();
    expect(packs.createTemplate).toHaveBeenCalledWith({
      articleId: 'a',
      serviceId: null,
      sessionCount: 8,
      validityDays: 30,
    });
  });

  it('reloads the templates and refreshes the version when saving a pack returns 412', async () => {
    const fresh = { ...packTemplate, version: 5, sessionCount: 20 };
    packs.templates.mockReturnValue(of([packTemplate]));
    packs.updateTemplate.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 412 })));
    const fixture = await start();
    const page = fixture.componentInstance as unknown as {
      openPackForm(template: SessionPackTemplate | null): void;
      savePack(): Promise<void>;
      packForm: FormGroup;
      packEditing(): SessionPackTemplate | null;
      packFormError(): string;
    };
    page.openPackForm(packTemplate);
    page.packForm.setValue({
      articleId: 'a',
      sessionCount: 12,
      serviceId: '',
      validityDays: null,
      active: true,
    });
    packs.templates.mockReturnValue(of([fresh]));
    await page.savePack();
    expect(packs.templates).toHaveBeenCalledTimes(2);
    expect(page.packEditing()?.version).toBe(5);
    expect(page.packFormError()).toContain('alterado entretanto');

    packs.updateTemplate.mockReturnValue(of(fresh));
    await page.savePack();
    expect(packs.updateTemplate.mock.calls[1][1].version).toBe(5);
  });

  it('bloqueia submissões duplas síncronas em setActive, removeFamily e importFromXd', async () => {
    const togglePending = new Subject<Article>();
    const familyPending = new Subject<void>();
    const importPending = new Subject<{
      importedArticles: number;
      updatedArticles: number;
      skipped: number;
    }>();
    api.setArticleActive.mockReturnValue(togglePending);
    api.deactivateArticleFamily.mockReturnValue(familyPending);
    api.importXdArticles.mockReturnValue(importPending);

    const fixture = await start();
    const page = fixture.componentInstance as unknown as {
      setActive(item: Article, active: boolean): Promise<void>;
      removeFamily(family: { id: string; name: string }): Promise<void>;
      importFromXd(): Promise<void>;
      busy(): boolean;
    };

    const firstToggle = page.setActive(article, false);
    const secondToggle = page.setActive(article, false);
    expect(api.setArticleActive).toHaveBeenCalledTimes(1);
    expect(page.busy()).toBe(true);
    togglePending.next({ ...article, active: false, version: 4 });
    togglePending.complete();
    await Promise.all([firstToggle, secondToggle]);
    expect(page.busy()).toBe(false);

    const firstRemove = page.removeFamily({ id: 'fam-1', name: 'Creme' });
    const secondRemove = page.removeFamily({ id: 'fam-1', name: 'Creme' });
    expect(api.deactivateArticleFamily).toHaveBeenCalledTimes(1);
    familyPending.next();
    familyPending.complete();
    await Promise.all([firstRemove, secondRemove]);

    const firstImport = page.importFromXd();
    const secondImport = page.importFromXd();
    expect(api.importXdArticles).toHaveBeenCalledTimes(1);
    importPending.next({ importedArticles: 1, updatedArticles: 0, skipped: 0 });
    importPending.complete();
    await Promise.all([firstImport, secondImport]);
  });
});
