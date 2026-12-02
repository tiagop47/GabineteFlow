import { TestBed } from '@angular/core/testing';
import { FormGroup } from '@angular/forms';
import { HttpErrorResponse, HttpHeaders } from '@angular/common/http';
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
    createArticleFamily: vi.fn(),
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

  it('works without XD: disables import button with explanation, and the catalog still loads (CX-17)', async () => {
    const fixture = await start();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('Creme');
    const importBtn = Array.from<HTMLButtonElement>(element.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Importar do XD'),
    )!;
    expect(importBtn).toBeTruthy();
    expect(importBtn.disabled).toBe(true);
    expect(element.textContent).toContain('Importação do XD indisponível nesta instalação');
    importBtn.click();
    expect(api.importXdArticles).not.toHaveBeenCalled();
  });

  it('offers the import when the XD is available', async () => {
    api.capabilities.mockReturnValue(of({ customerRead: true }));
    const fixture = await start();
    expect(fixture.nativeElement.textContent).toContain('Importar do XD');
  });

  function button(root: ParentNode, label: string): HTMLButtonElement {
    return Array.from(root.querySelectorAll<HTMLButtonElement>('button')).find(
      (item) => item.textContent?.trim() === label,
    )!;
  }

  function openDeactivation(fixture: Awaited<ReturnType<typeof start>>, kind: 'article' | 'pack') {
    const element = fixture.nativeElement as HTMLElement;
    const heading = kind === 'article' ? 'articles-heading' : 'packs-heading';
    const table = element.querySelector(`[aria-labelledby="${heading}"] table`)!;
    button(table, 'Desativar').click();
    fixture.detectChanges();
    return element.querySelector('dialog')!;
  }

  it('keeps the catalog visible and retries a transient XD capability failure', async () => {
    const response = new Subject<{ customerRead: boolean }>();
    api.capabilities
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(response);
    const fixture = await start();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('Creme');
    expect(element.textContent).not.toContain('indisponível nesta instalação');
    const importButton = button(element, 'Importar do XD');
    expect(importButton.disabled).toBe(true);

    const retry = button(element, 'Verificar ligação ao XD');
    retry.click();
    fixture.detectChanges();
    expect(retry.disabled).toBe(true);
    expect(retry.textContent).toContain('A verificar…');
    response.next({ customerRead: true });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.capabilities).toHaveBeenCalledTimes(2);
    expect(importButton.disabled).toBe(false);
    expect(element.contains(retry)).toBe(false);
  });

  it('requires an explicit price for a new article, including zero, and shows inline errors on invalid submit', async () => {
    api.createArticle.mockReturnValue(of({ ...article, price: 0 }));
    const fixture = await start();
    const page = fixture.nativeElement as HTMLElement;
    button(page, 'Novo artigo').click();
    fixture.detectChanges();
    const dialog = page.querySelector('dialog')!;
    const name = dialog.querySelector<HTMLInputElement>('input[formControlName=name]')!;
    const price = dialog.querySelector<HTMLInputElement>('input[formControlName=price]')!;
    name.value = 'Serviço de teste';
    name.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    const save = button(dialog, 'Guardar');
    expect(price.value).toBe('');
    expect(save.disabled).toBe(false);
    save.click();
    fixture.detectChanges();
    expect(api.createArticle).not.toHaveBeenCalled();
    expect(price.getAttribute('aria-invalid')).toBe('true');
    const priceErrorId = price.getAttribute('aria-describedby');
    expect(priceErrorId).toBeTruthy();
    expect(dialog.querySelector(`#${priceErrorId}`)?.textContent).toContain('preço');

    price.value = '0';
    price.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(price.getAttribute('aria-invalid')).toBeNull();
    save.click();
    await fixture.whenStable();
    expect(api.createArticle).toHaveBeenCalledExactlyOnceWith(
      expect.objectContaining({ name: 'Serviço de teste', price: 0 }),
    );
  });

  it('refreshes an article after 412 and only sends its new version after a second confirmation', async () => {
    const name = 'X'.repeat(200);
    const fresh = { ...article, version: 4, name, price: 15 };
    api.articles.mockReturnValueOnce(of([article])).mockReturnValue(of([fresh]));
    api.setArticleActive
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 412 })))
      .mockReturnValueOnce(of({ ...fresh, active: false }));
    const fixture = await start();
    const dialog = openDeactivation(fixture, 'article');

    button(dialog, 'Desativar').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(dialog.querySelector('.wrap-anywhere')?.textContent).toContain(name);
    expect(dialog.textContent).toContain('15,00');
    expect(api.setArticleActive).toHaveBeenCalledExactlyOnceWith(article.id, false, 3);

    button(dialog, 'Desativar').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.setArticleActive).toHaveBeenLastCalledWith(article.id, false, 4);
    expect(fixture.nativeElement.querySelector('dialog')).toBeNull();
  });

  it('refreshes a pack after 412 and sends its new values with active false', async () => {
    const name = 'Y'.repeat(200);
    const fresh = { ...packTemplate, version: 3, articleName: name, sessionCount: 12 };
    packs.templates.mockReturnValueOnce(of([packTemplate])).mockReturnValue(of([fresh]));
    packs.updateTemplate
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 412 })))
      .mockReturnValueOnce(of({ ...fresh, active: false }));
    const fixture = await start();
    const dialog = openDeactivation(fixture, 'pack');

    button(dialog, 'Desativar').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(dialog.querySelector('.wrap-anywhere')?.textContent).toContain(name);
    expect(dialog.textContent).toContain('12 sessões');
    expect(packs.updateTemplate).toHaveBeenCalledExactlyOnceWith(
      packTemplate.id,
      expect.objectContaining({ version: 2, active: false }),
    );

    button(dialog, 'Desativar').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(packs.updateTemplate).toHaveBeenLastCalledWith(
      packTemplate.id,
      expect.objectContaining({ version: 3, active: false, sessionCount: 12 }),
    );
  });

  it('retries a failed article refresh without sending a stale version and reports an inactive target', async () => {
    api.articles
      .mockReturnValueOnce(of([article]))
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(of([{ ...article, version: 4, active: false }]));
    api.setArticleActive.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 412 })));
    const fixture = await start();
    const dialog = openDeactivation(fixture, 'article');
    button(dialog, 'Desativar').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(button(dialog, 'Desativar')).toBeUndefined();
    expect(dialog.textContent).toContain('Não foi possível atualizar os dados');

    button(dialog, 'Atualizar dados').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(dialog.textContent).toContain('O artigo já está desativado.');
    expect(button(dialog, 'Desativar')).toBeUndefined();
    expect(api.setArticleActive).toHaveBeenCalledTimes(1);
  });

  it('explains that a pack disappeared during refresh and removes confirmation', async () => {
    packs.templates.mockReturnValueOnce(of([packTemplate])).mockReturnValueOnce(of([]));
    packs.updateTemplate.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 412 })));
    const fixture = await start();
    const dialog = openDeactivation(fixture, 'pack');
    button(dialog, 'Desativar').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(dialog.textContent).toContain('O pack deixou de estar disponível.');
    expect(button(dialog, 'Desativar')).toBeUndefined();
    expect(packs.updateTemplate).toHaveBeenCalledTimes(1);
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

  it('shows a load failure as a danger alert with retry and hides all empty states (CX-16)', async () => {
    const response = new Subject<Article[]>();
    api.articles
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(response);
    const fixture = await start();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('gf-alert [role="alert"]')).not.toBeNull();
    expect(element.textContent).not.toContain('Ainda não há artigos');
    expect(element.textContent).not.toContain('Ainda não há famílias');
    expect(element.textContent).not.toContain('Ainda não há packs de sessões');

    const retry = Array.from<HTMLButtonElement>(element.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Tentar novamente'),
    )!;
    expect(retry).toBeTruthy();
    retry.click();
    fixture.detectChanges();
    expect(element.contains(retry)).toBe(true);
    expect(retry.disabled).toBe(true);
    expect(retry.textContent).toContain('A tentar…');
    response.next([article]);
    await fixture.whenStable();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();

    expect(api.articles).toHaveBeenCalledTimes(2);
    expect(element.textContent).toContain('Creme');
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
    expect(
      element.querySelectorAll('section[aria-busy="true"], details[aria-busy="true"]').length,
    ).toBe(3);

    reloadArticles.next([updated]);
    reloadArticles.complete();
    await saving;
    fixture.detectChanges();

    expect(
      element.querySelectorAll('section[aria-busy="true"], details[aria-busy="true"]').length,
    ).toBe(0);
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
      serviceId: '__ANY__',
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
      serviceId: '__ANY__',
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
      serviceId: '__ANY__',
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
    api.capabilities.mockReturnValue(of({ customerRead: true }));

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

  it('requires danger confirmation dialog before deactivating family, pack or article (CX-15)', async () => {
    api.articleFamilies.mockReturnValue(
      of([
        {
          id: 'f1',
          version: 1,
          name: 'Cosmética',
          parentId: null,
          sortOrder: 0,
          active: true,
          fromXd: false,
        },
      ]),
    );
    packs.templates.mockReturnValue(of([packTemplate]));
    api.deactivateArticleFamily.mockReturnValue(of(void 0));
    packs.updateTemplate.mockReturnValue(of({ ...packTemplate, active: false }));
    api.setArticleActive.mockReturnValue(of({ ...article, active: false }));

    const fixture = await start();
    const element = fixture.nativeElement as HTMLElement;
    const confirmDanger = () => {
      const dialog = element.querySelector('dialog') as HTMLDialogElement;
      expect(dialog).not.toBeNull();
      const confirm = Array.from<HTMLButtonElement>(dialog.querySelectorAll('button')).find(
        (b) => b.textContent?.trim() === 'Desativar',
      )!;
      expect(confirm.className).toContain('border-danger');
      confirm.click();
    };

    // 1. Family deactivation
    const familyBtn = element.querySelector<HTMLButtonElement>(
      '[aria-labelledby="families-heading"] button[aria-label*="Cosmética"]',
    )!;
    familyBtn.click();
    fixture.detectChanges();
    expect(api.deactivateArticleFamily).not.toHaveBeenCalled();
    confirmDanger();
    await fixture.whenStable();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    expect(api.deactivateArticleFamily).toHaveBeenCalledWith('f1');

    // 2. Pack deactivation
    const packBtn = Array.from<HTMLButtonElement>(
      element.querySelectorAll('[aria-labelledby="packs-heading"] button'),
    ).find((b) => b.textContent?.trim() === 'Desativar')!;
    packBtn.click();
    fixture.detectChanges();
    expect(packs.updateTemplate).not.toHaveBeenCalled();
    confirmDanger();
    await fixture.whenStable();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    expect(packs.updateTemplate).toHaveBeenCalledWith(
      't1',
      expect.objectContaining({ active: false }),
    );

    // 3. Article deactivation
    const articleBtn = Array.from<HTMLButtonElement>(
      element.querySelectorAll('[aria-labelledby="articles-heading"] button'),
    ).find((b) => b.textContent?.trim() === 'Desativar')!;
    articleBtn.click();
    fixture.detectChanges();
    expect(api.setArticleActive).not.toHaveBeenCalled();
    confirmDanger();
    await fixture.whenStable();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    expect(api.setArticleActive).toHaveBeenCalledWith('a', false, 3);
  });

  it('wraps articles table in overflow-x-auto and labels Estado cell (M12)', async () => {
    const fixture = await start();
    const element = fixture.nativeElement as HTMLElement;
    const table = element.querySelector('[aria-labelledby="articles-heading"] table.report-table');
    expect(table).not.toBeNull();
    expect(table?.parentElement?.classList.contains('overflow-x-auto')).toBe(true);
    expect(table?.querySelector('td[data-label="Estado"]')).not.toBeNull();
  });

  it('keeps pack submit enabled and displays inline field errors when submitting an invalid pack form', async () => {
    packs.createTemplate.mockReturnValue(of(packTemplate));
    const fixture = await start();
    const page = fixture.nativeElement as HTMLElement;
    button(page, 'Novo pack').click();
    fixture.detectChanges();
    const dialog = page.querySelector('dialog')!;
    const select = dialog.querySelector<HTMLSelectElement>('select[formControlName=articleId]')!;
    const sessions = dialog.querySelector<HTMLInputElement>('input[formControlName=sessionCount]')!;
    const save = button(dialog, 'Guardar');
    expect(save.disabled).toBe(false);

    sessions.value = '0';
    sessions.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    save.click();
    fixture.detectChanges();

    expect(packs.createTemplate).not.toHaveBeenCalled();
    expect(select.getAttribute('aria-invalid')).toBe('true');
    expect(
      dialog.querySelector(`#${select.getAttribute('aria-describedby')}`)?.textContent,
    ).toContain('artigo');
    expect(sessions.getAttribute('aria-invalid')).toBe('true');
    expect(
      dialog.querySelector(`#${sessions.getAttribute('aria-describedby')}`)?.textContent,
    ).toContain('sessões');
  });

  it('shows busy labels while adding a family or activating an article or pack', async () => {
    const inactiveArticle = { ...article, id: 'a-off', active: false, sellable: false };
    const inactivePack = { ...packTemplate, id: 't-off', active: false };
    api.articles.mockReturnValue(of([article, inactiveArticle]));
    packs.templates.mockReturnValue(of([inactivePack]));

    const addPending = new Subject<unknown>();
    const articlePending = new Subject<Article>();
    const packPending = new Subject<SessionPackTemplate>();
    api.createArticleFamily.mockReturnValue(addPending);
    api.setArticleActive.mockReturnValue(articlePending);
    packs.updateTemplate.mockReturnValue(packPending);

    const fixture = await start();
    const page = fixture.nativeElement as HTMLElement;

    // 1. Add family busy label
    button(page, 'Nova família').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const familyInput = page.querySelector<HTMLInputElement>('input[name="familyName"]')!;
    familyInput.value = 'Nova família';
    familyInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    const addBtn = button(page, 'Adicionar família');
    addBtn.click();
    fixture.detectChanges();
    expect(addBtn.disabled).toBe(true);
    expect(addBtn.getAttribute('aria-busy')).toBe('true');
    expect(addBtn.textContent?.trim()).toBe('A adicionar…');
    addPending.next({
      id: 'f-new',
      version: 1,
      name: 'Nova família',
      parentId: null,
      sortOrder: 0,
      active: true,
      fromXd: false,
    });
    addPending.complete();
    await fixture.whenStable();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    expect(addBtn.textContent?.trim()).toBe('Adicionar família');

    // 2. Activate article busy label
    const articleSection = page.querySelector('[aria-labelledby="articles-heading"]')!;
    const activateArticleBtn = button(articleSection, 'Ativar');
    activateArticleBtn.click();
    fixture.detectChanges();
    expect(activateArticleBtn.disabled).toBe(true);
    expect(activateArticleBtn.getAttribute('aria-busy')).toBe('true');
    expect(activateArticleBtn.textContent?.trim()).toBe('A ativar…');
    articlePending.next({ ...inactiveArticle, active: true, sellable: true, version: 4 });
    articlePending.complete();
    await fixture.whenStable();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();

    // 3. Activate pack busy label
    const packSection = page.querySelector('[aria-labelledby="packs-heading"]')!;
    const activatePackBtn = button(packSection, 'Ativar');
    activatePackBtn.click();
    fixture.detectChanges();
    expect(activatePackBtn.disabled).toBe(true);
    expect(activatePackBtn.getAttribute('aria-busy')).toBe('true');
    expect(activatePackBtn.textContent?.trim()).toBe('A ativar…');
    packPending.next({ ...inactivePack, active: true, version: 3 });
    packPending.complete();
    await fixture.whenStable();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
  });

  it('CX-115: mostra falha a ler serviços com repetição e exige escolha explícita antes de gravar pack para qualquer serviço', async () => {
    const svc = {
      id: 'svc-1',
      name: 'Fisioterapia',
      durationMinutes: 45,
      price: 50,
      active: true,
      version: 1,
    };
    api.services
      .mockReturnValueOnce(
        throwError(
          () =>
            new HttpErrorResponse({
              status: 503,
              headers: new HttpHeaders({ 'X-Correlation-Id': '0HM0000000001:00000015' }),
            }),
        ),
      )
      .mockReturnValueOnce(of([svc]));
    packs.createTemplate.mockReturnValue(of(packTemplate));

    const fixture = await start();
    const page = fixture.nativeElement as HTMLElement;
    button(page, 'Novo pack').click();
    fixture.detectChanges();
    const dialog = page.querySelector('dialog')!;

    // Read failure is shown inside the pack dialog with retry + copy reference, never hidden as empty list.
    expect(dialog.textContent).toContain('Não foi possível carregar os serviços');
    expect(dialog.querySelector('gf-error-reference button')?.textContent?.trim()).toBe(
      'Copiar referência',
    );

    // Selecting article without explicitly picking a service or «Qualquer serviço» must not save!
    const articleSelect = dialog.querySelector<HTMLSelectElement>(
      'select[formControlName="articleId"]',
    )!;
    articleSelect.value = 'a';
    articleSelect.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    button(dialog, 'Guardar').click();
    fixture.detectChanges();
    expect(packs.createTemplate).not.toHaveBeenCalled();
    const serviceSelect = dialog.querySelector<HTMLSelectElement>(
      'select[formControlName="serviceId"]',
    )!;
    expect(serviceSelect.getAttribute('aria-invalid')).toBe('true');

    // Retrying services keeps the open form/article selection and populates the options.
    button(dialog, 'Tentar novamente').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.services).toHaveBeenCalledTimes(2);
    expect(articleSelect.value).toBe('a');
    expect(dialog.textContent).toContain('Fisioterapia');
    expect(dialog.textContent).not.toContain('Não foi possível carregar os serviços');

    // Explicit choice of «Qualquer serviço» saves serviceId: null.
    serviceSelect.value = '__ANY__';
    serviceSelect.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    button(dialog, 'Guardar').click();
    await fixture.whenStable();
    expect(packs.createTemplate).toHaveBeenCalledWith({
      articleId: 'a',
      serviceId: null,
      sessionCount: 10,
      validityDays: null,
    });
  });
});
