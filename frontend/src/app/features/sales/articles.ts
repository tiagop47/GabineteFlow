import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  OnInit,
  computed,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import {
  AbstractControl,
  FormBuilder,
  FormsModule,
  ReactiveFormsModule,
  ValidationErrors,
  Validators,
} from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { euros, countLabel } from '../../core/format';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { errorDetails } from '../../core/errors';
import { Article, ArticleFamily, ArticleKind, Service } from '../../core/models';
import { Dialog } from '../../shared/dialog';
import { ErrorReference } from '../../shared/error-reference';
import { Icon } from '../../shared/icon';
import { ListPages, paged } from '../../shared/paged';
import { LoadError } from '../../shared/load-error';
import { UnsavedLeaveDialog } from '../../shared/unsaved-leave-dialog';
import { PageHeader } from '../../shared/ui/page-header';
import {
  UiAlert,
  UiButton,
  UiCard,
  UiEmptyState,
  UiField,
  UiSkeleton,
  UiTable,
} from '../../shared/ui/primitives';
import { SessionPackTemplate, SessionPacksApi } from './session-packs-api';

const plain = (text: string) => text.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();

// step="1" does not stop ngSubmit: the contract fields are integers, so reject fractions.
const integer = (control: AbstractControl): ValidationErrors | null => {
  const value = control.value;
  if (value === null || value === undefined || value === '') return null;
  return Number.isInteger(Number(value)) ? null : { integer: true };
};

@Component({
  selector: 'gf-articles',
  imports: [
    UiCard,
    ReactiveFormsModule,
    FormsModule,
    RouterLink,
    Dialog,
    ErrorReference,
    Icon,
    ListPages,
    LoadError,
    PageHeader,
    UiAlert,
    UiButton,
    UiEmptyState,
    UiField,
    UiSkeleton,
    UiTable,
    UnsavedLeaveDialog,
  ],
  templateUrl: './articles.html',
  styleUrl: './sales.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Articles implements OnInit {
  protected readonly countLabel = countLabel;
  private readonly api = inject(ClinicApi);
  private readonly packs = inject(SessionPacksApi);
  protected readonly departure = new DraftDeparture();

  protected readonly euros = euros;
  protected readonly loading = signal(true);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly errorRef = signal<string | null>(null);
  protected readonly formError = signal('');
  protected readonly formErrorRef = signal<string | null>(null);
  protected readonly notice = signal('');
  protected readonly articles = signal<Article[]>([]);
  protected readonly families = signal<ArticleFamily[]>([]);
  protected readonly initialLoading = computed(
    () => this.loading() && !this.articles().length && !this.families().length,
  );
  protected readonly refreshing = computed(
    () => this.loading() && (this.articles().length > 0 || this.families().length > 0),
  );
  protected readonly xdStatus = signal<
    'loading' | 'available' | 'unavailable' | 'error' | 'retrying'
  >('loading');
  protected readonly importingXd = signal(false);
  protected readonly addingFamily = signal(false);
  protected readonly activatingArticleId = signal<string | null>(null);
  protected readonly activatingPackId = signal<string | null>(null);
  protected readonly articleConflict = signal<'reload' | 'confirm' | null>(null);
  protected readonly editing = signal<Article | null>(null);
  protected readonly formOpen = signal(false);
  protected readonly confirmArticleDiscard = signal(false);
  protected readonly familyName = signal('');
  protected readonly familyParent = signal('');
  protected readonly showFamilyForm = signal(false);
  protected readonly pendingDeactivation = signal<
    | { kind: 'family'; family: ArticleFamily }
    | { kind: 'pack'; template: SessionPackTemplate }
    | { kind: 'article'; article: Article }
    | null
  >(null);
  protected readonly deactivationError = signal('');
  protected readonly deactivationErrorRef = signal<string | null>(null);
  protected readonly deactivationNeedsRefresh = signal(false);
  protected readonly deactivationStatus = signal('');
  private readonly cancelDeactivationButton = viewChild<ElementRef<HTMLButtonElement>>(
    'cancelDeactivationButton',
  );

  constructor() {
    afterRenderEffect(() => {
      this.cancelDeactivationButton()?.nativeElement.focus();
    });
  }

  protected readonly anyServiceValue = '__ANY__';
  protected readonly packTemplates = signal<SessionPackTemplate[]>([]);
  protected readonly packTemplatesFailed = signal(false);
  protected readonly services = signal<Service[]>([]);
  protected readonly servicesStatus = signal<'loading' | 'loaded' | 'error'>('loading');
  protected readonly servicesError = signal('');
  protected readonly servicesErrorRef = signal<string | null>(null);
  protected readonly packFormOpen = signal(false);
  protected readonly confirmPackDiscard = signal(false);
  protected readonly packEditing = signal<SessionPackTemplate | null>(null);
  protected readonly packFormError = signal('');
  protected readonly packFormErrorRef = signal<string | null>(null);

  // Packs only apply to local articles; an article already templated cannot get a second one.
  protected readonly packArticleOptions = computed(() => {
    const templated = new Set(this.packTemplates().map((template) => template.articleId));
    return this.articles().filter((article) => !article.fromXd && !templated.has(article.id));
  });

  protected readonly packServiceOptions = computed(() =>
    this.services()
      .filter((service) => service.active)
      .sort((a, b) => a.name.localeCompare(b.name, 'pt')),
  );

  // Keep the current service option visible when editing a pack whose service is inactive or unreadable.
  protected readonly missingEditedServiceOption = computed(() => {
    const editing = this.packEditing();
    if (!editing?.serviceId) return null;
    if (this.packServiceOptions().some((service) => service.id === editing.serviceId)) return null;
    return { id: editing.serviceId, name: editing.serviceName ?? 'Serviço atual' };
  });

  protected readonly packForm = inject(FormBuilder).group({
    articleId: ['', Validators.required],
    sessionCount: [10, [Validators.required, Validators.min(1), Validators.max(200), integer]],
    serviceId: ['', Validators.required],
    validityDays: [null as number | null, [Validators.min(1), Validators.max(3650), integer]],
    active: [true],
  });

  protected readonly activeFamilies = computed(() => {
    const byId = new Map(this.families().map((x) => [x.id, x]));
    const label = (family: ArticleFamily): string => {
      const parent = family.parentId ? byId.get(family.parentId) : undefined;
      return parent ? `${label(parent)} › ${family.name}` : family.name;
    };
    return this.families()
      .filter((x) => x.active)
      .map((x) => ({ ...x, label: label(x) }))
      .sort((a, b) => a.label.localeCompare(b.label, 'pt'));
  });

  protected readonly articleSearch = signal('');
  private readonly matchingArticles = computed(() => {
    const query = plain(this.articleSearch().trim());
    return query
      ? this.articles().filter((x) => plain(`${x.name} ${x.code ?? ''}`).includes(query))
      : this.articles();
  });
  protected readonly articlePages = paged(() => this.matchingArticles(), {
    resetWhen: () => this.articleSearch(),
  });
  protected readonly familyPages = paged(() => this.activeFamilies());

  protected readonly form = inject(FormBuilder).nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(200)]],
    code: ['', Validators.maxLength(25)],
    price: [
      null as number | null,
      [Validators.required, Validators.min(0), Validators.max(999999.99)],
    ],
    taxRate: [23, [Validators.required, Validators.min(0), Validators.max(100)]],
    kind: ['Product' as ArticleKind, Validators.required],
    familyId: [''],
  });

  ngOnInit(): void {
    void this.load();
    void this.loadXdStatus();
  }

  protected async loadXdStatus(): Promise<void> {
    if (this.xdStatus() === 'retrying') return;
    if (this.xdStatus() === 'error') this.xdStatus.set('retrying');
    try {
      const capabilities = await firstValueFrom(this.api.capabilities());
      this.xdStatus.set(capabilities.customerRead ? 'available' : 'unavailable');
    } catch {
      this.xdStatus.set('error');
    }
  }

  protected async load(): Promise<void> {
    if (this.busy()) return;
    this.loading.set(true);
    this.busy.set(true);
    this.servicesStatus.set('loading');
    this.servicesError.set('');
    this.servicesErrorRef.set(null);
    try {
      // The catalog stays usable even if the packs or services endpoints are not reachable yet,
      // but failed reads are shown as errors rather than disguised as empty lists.
      const [families, articles, packTemplates, servicesResult] = await Promise.all([
        firstValueFrom(this.api.articleFamilies()),
        firstValueFrom(this.api.articles()),
        firstValueFrom(this.packs.templates()).then(
          (templates) => ({ failed: false, templates }),
          () => ({ failed: true, templates: [] as SessionPackTemplate[] }),
        ),
        firstValueFrom(this.api.services()).then(
          (list) => ({ failed: false as const, list }),
          (error) => ({ failed: true as const, error }),
        ),
      ]);
      this.families.set(families);
      this.articles.set(articles);
      this.packTemplatesFailed.set(packTemplates.failed);
      this.packTemplates.set(packTemplates.templates);
      if (servicesResult.failed) {
        const details = errorDetails(servicesResult.error);
        this.servicesStatus.set('error');
        this.servicesError.set(details.message);
        this.servicesErrorRef.set(details.reference);
      } else {
        this.services.set(servicesResult.list);
        this.servicesStatus.set('loaded');
      }
      this.error.set('');
      this.errorRef.set(null);
    } catch (error) {
      const details = errorDetails(error);
      this.error.set(details.message);
      this.errorRef.set(details.reference);
    } finally {
      this.busy.set(false);
      this.loading.set(false);
    }
  }

  protected async reloadServices(): Promise<void> {
    if (this.servicesStatus() === 'loading') return;
    this.servicesStatus.set('loading');
    this.servicesError.set('');
    this.servicesErrorRef.set(null);
    try {
      const list = await firstValueFrom(this.api.services());
      this.services.set(list);
      this.servicesStatus.set('loaded');
    } catch (error) {
      const details = errorDetails(error);
      this.servicesStatus.set('error');
      this.servicesError.set(details.message);
      this.servicesErrorRef.set(details.reference);
    }
  }

  protected familyLabel(id: string | null | undefined): string {
    return this.activeFamilies().find((x) => x.id === id)?.label ?? '—';
  }

  protected openForm(article: Article | null): void {
    this.formError.set('');
    this.formErrorRef.set(null);
    this.articleConflict.set(null);
    this.confirmArticleDiscard.set(false);
    this.editing.set(article);
    this.form.reset({
      name: article?.name ?? '',
      code: article?.code ?? '',
      price: article?.price ?? null,
      taxRate: article?.taxRate ?? 23,
      kind: article?.kind ?? 'Product',
      familyId: article?.familyId ?? '',
    });
    this.formOpen.set(true);
  }

  hasUnsavedChanges(): boolean {
    return (
      (this.formOpen() && this.form.dirty) ||
      (this.packFormOpen() && this.packForm.dirty) ||
      Boolean(this.familyName() || this.familyParent())
    );
  }

  requestLeaveConfirmation() {
    return this.departure.request();
  }

  protected requestCloseArticleForm(): void {
    if (this.busy()) return;
    if (this.form.dirty || this.formError() || this.articleConflict()) {
      this.confirmArticleDiscard.set(true);
      return;
    }
    this.formOpen.set(false);
  }

  protected discardArticleForm(): void {
    if (this.busy()) return;
    this.confirmArticleDiscard.set(false);
    this.formOpen.set(false);
  }

  protected requestClosePackForm(): void {
    if (this.busy()) return;
    if (this.packForm.dirty || this.packFormError()) {
      this.confirmPackDiscard.set(true);
      return;
    }
    this.packFormOpen.set(false);
  }

  protected discardPackForm(): void {
    if (this.busy()) return;
    this.confirmPackDiscard.set(false);
    this.packFormOpen.set(false);
  }

  protected async save(confirmConflict = false): Promise<void> {
    const conflict = this.articleConflict();
    if (this.busy() || conflict === 'reload' || (conflict === 'confirm' && !confirmConflict))
      return;
    this.form.markAllAsTouched();
    if (this.form.invalid) return;
    const value = this.form.getRawValue();
    if (value.price === null) return;
    const body = {
      name: value.name,
      code: value.code || null,
      price: value.price,
      taxRate: value.taxRate,
      kind: value.kind,
      familyId: value.familyId || null,
    };
    const editing = this.editing();
    const saved = await this.run(
      () =>
        firstValueFrom(
          editing
            ? this.api.updateArticle(editing.id, { ...body, version: editing.version })
            : this.api.createArticle(body),
        ),
      this.formError,
      async (error) => {
        if (!(error instanceof HttpErrorResponse) || error.status !== 412 || !editing) return;
        this.articleConflict.set('reload');
        await this.reloadArticleDraft(editing.id);
      },
    );
    if (saved) {
      this.confirmArticleDiscard.set(false);
      this.formOpen.set(false);
      this.notice.set(`Artigo «${saved.name}» guardado.`);
      await this.load();
    }
  }

  protected async setActive(
    article: Article,
    active: boolean,
    targetError = this.error,
  ): Promise<boolean> {
    if (this.busy()) return false;
    if (active) this.activatingArticleId.set(article.id);
    try {
      const updated = await this.run(
        () => firstValueFrom(this.api.setArticleActive(article.id, active, article.version)),
        targetError,
        async (error) => {
          if (!(error instanceof HttpErrorResponse) || error.status !== 412) return;
          if (targetError === this.deactivationError) {
            await this.refreshDeactivation();
            return;
          }
          try {
            this.articles.set(await firstValueFrom(this.api.articles()));
            targetError.set('Este artigo foi alterado entretanto. Confira o estado atualizado.');
            this.errorRefFor(targetError).set(null);
          } catch (reloadError) {
            const details = errorDetails(reloadError);
            targetError.set(details.message);
            this.errorRefFor(targetError).set(details.reference);
          }
        },
      );
      if (updated) {
        await this.load();
        return true;
      }
      return false;
    } finally {
      if (this.activatingArticleId() === article.id) this.activatingArticleId.set(null);
    }
  }

  protected async retryArticleConflict(): Promise<void> {
    const editing = this.editing();
    if (editing && this.articleConflict() === 'reload') {
      await this.run(() => this.reloadArticleDraft(editing.id), this.formError);
    }
  }

  private async reloadArticleDraft(id: string): Promise<void> {
    try {
      const articles = await firstValueFrom(this.api.articles());
      this.articles.set(articles);
      const latest = articles.find((article) => article.id === id);
      if (!latest || latest.fromXd) {
        this.formError.set('O artigo já não está disponível para edição.');
        this.formErrorRef.set(null);
        return;
      }
      this.editing.set(latest);
      this.articleConflict.set('confirm');
      this.formError.set('');
      this.formErrorRef.set(null);
    } catch (error) {
      const details = errorDetails(error);
      this.formError.set(details.message);
      this.formErrorRef.set(details.reference);
    }
  }

  protected async addFamily(): Promise<void> {
    const name = this.familyName().trim();
    if (!name || this.busy()) return;
    this.addingFamily.set(true);
    try {
      const saved = await this.run(() =>
        firstValueFrom(
          this.api.createArticleFamily({ name, parentId: this.familyParent() || null }),
        ),
      );
      if (saved) {
        this.familyName.set('');
        this.familyParent.set('');
        await this.load();
      }
    } finally {
      this.addingFamily.set(false);
    }
  }

  protected async removeFamily(family: ArticleFamily, targetError = this.error): Promise<boolean> {
    if (this.busy()) return false;
    let removed = false;
    await this.run(async () => {
      await firstValueFrom(this.api.deactivateArticleFamily(family.id));
      removed = true;
    }, targetError);
    if (removed) {
      await this.load();
      return true;
    }
    return false;
  }

  protected requestDeactivateFamily(family: ArticleFamily): void {
    if (this.busy()) return;
    this.resetDeactivationStatus();
    this.pendingDeactivation.set({ kind: 'family', family });
  }

  protected requestDeactivatePack(template: SessionPackTemplate): void {
    if (this.busy()) return;
    this.resetDeactivationStatus();
    this.pendingDeactivation.set({ kind: 'pack', template });
  }

  protected requestDeactivateArticle(article: Article): void {
    if (this.busy()) return;
    this.resetDeactivationStatus();
    this.pendingDeactivation.set({ kind: 'article', article });
  }

  protected closeDeactivationDialog(): void {
    if (this.busy()) return;
    this.pendingDeactivation.set(null);
    this.resetDeactivationStatus();
  }

  private resetDeactivationStatus(): void {
    this.deactivationError.set('');
    this.deactivationNeedsRefresh.set(false);
    this.deactivationStatus.set('');
  }

  protected async confirmDeactivation(): Promise<void> {
    const target = this.pendingDeactivation();
    if (!target || this.busy() || this.deactivationNeedsRefresh() || this.deactivationStatus())
      return;
    let succeeded = false;
    if (target.kind === 'family') {
      succeeded = await this.removeFamily(target.family, this.deactivationError);
    } else if (target.kind === 'pack') {
      succeeded = await this.setPackActive(target.template, false, this.deactivationError);
    } else {
      succeeded = await this.setActive(target.article, false, this.deactivationError);
    }
    if (succeeded) this.closeDeactivationDialog();
  }

  protected async retryDeactivationRefresh(): Promise<void> {
    await this.run(() => this.refreshDeactivation(), this.deactivationError);
  }

  private async refreshDeactivation(): Promise<void> {
    const target = this.pendingDeactivation();
    if (!target || target.kind === 'family') return;
    this.deactivationNeedsRefresh.set(true);
    try {
      if (target.kind === 'article') {
        const articles = await firstValueFrom(this.api.articles());
        this.articles.set(articles);
        const article = articles.find((item) => item.id === target.article.id);
        if (article?.active) {
          this.pendingDeactivation.set({ kind: 'article', article });
          this.deactivationError.set(
            'O artigo foi alterado. Confira os dados atuais antes de confirmar.',
          );
          this.deactivationErrorRef.set(null);
        } else {
          this.deactivationStatus.set(
            article ? 'O artigo já está desativado.' : 'O artigo deixou de estar disponível.',
          );
        }
      } else {
        const templates = await firstValueFrom(this.packs.templates());
        this.packTemplatesFailed.set(false);
        this.packTemplates.set(templates);
        const template = templates.find((item) => item.id === target.template.id);
        if (template?.active) {
          this.pendingDeactivation.set({ kind: 'pack', template });
          this.deactivationError.set(
            'O pack foi alterado. Confira os dados atuais antes de confirmar.',
          );
          this.deactivationErrorRef.set(null);
        } else {
          this.deactivationStatus.set(
            template ? 'O pack já está desativado.' : 'O pack deixou de estar disponível.',
          );
        }
      }
      this.deactivationNeedsRefresh.set(false);
      if (this.deactivationStatus()) {
        this.deactivationError.set('');
        this.deactivationErrorRef.set(null);
      }
    } catch (error) {
      const details = errorDetails(error);
      this.deactivationError.set(`Não foi possível atualizar os dados. ${details.message}`);
      this.deactivationErrorRef.set(details.reference);
    }
  }

  protected async importFromXd(): Promise<void> {
    if (this.busy() || this.xdStatus() !== 'available') return;
    this.notice.set('');
    this.importingXd.set(true);
    try {
      const result = await this.run(() => firstValueFrom(this.api.importXdArticles()));
      if (result) {
        this.notice.set(
          `Importação do XD concluída: ${result.importedArticles} artigos novos, ${result.updatedArticles} atualizados, ${result.skipped} ignorados.`,
        );
        await this.load();
      }
    } finally {
      this.importingXd.set(false);
    }
  }

  protected packServiceName(template: SessionPackTemplate): string {
    return template.serviceName ?? 'Qualquer serviço';
  }

  protected openPackForm(template: SessionPackTemplate | null): void {
    this.packFormError.set('');
    this.packFormErrorRef.set(null);
    this.confirmPackDiscard.set(false);
    this.packEditing.set(template);
    this.packForm.reset({
      articleId: template?.articleId ?? '',
      sessionCount: template?.sessionCount ?? 10,
      serviceId: template ? (template.serviceId ?? this.anyServiceValue) : '',
      validityDays: template?.validityDays ?? null,
      active: template?.active ?? true,
    });
    if (template) this.packForm.controls.articleId.disable();
    else this.packForm.controls.articleId.enable();
    this.packFormOpen.set(true);
  }

  protected async savePack(): Promise<void> {
    if (this.busy()) return;
    this.packForm.markAllAsTouched();
    if (this.packForm.invalid) return;
    const value = this.packForm.getRawValue();
    const sessionCount = Number(value.sessionCount);
    const validityDays = value.validityDays ? Number(value.validityDays) : null;
    const serviceId = value.serviceId === this.anyServiceValue ? null : value.serviceId || null;
    const editing = this.packEditing();
    const saved = await this.run(
      () =>
        firstValueFrom(
          editing
            ? this.packs.updateTemplate(editing.id, {
                serviceId,
                sessionCount,
                validityDays,
                active: value.active ?? true,
                version: editing.version,
              })
            : this.packs.createTemplate({
                articleId: value.articleId ?? '',
                serviceId,
                sessionCount,
                validityDays,
              }),
        ),
      this.packFormError,
      async (error) => {
        if (!(error instanceof HttpErrorResponse) || error.status !== 412) return;
        const reloaded = await this.reloadPackTemplates();
        this.packFormError.set(
          reloaded
            ? 'Este pack foi alterado entretanto. A lista foi atualizada; confira os dados e guarde novamente.'
            : 'Este pack foi alterado entretanto. Não foi possível atualizar a lista; recarregue a página.',
        );
      },
    );
    if (saved) {
      this.confirmPackDiscard.set(false);
      this.packFormOpen.set(false);
      this.notice.set(`Pack de sessões de «${saved.articleName}» guardado.`);
      await this.load();
    }
  }

  protected async setPackActive(
    template: SessionPackTemplate,
    active: boolean,
    targetError = this.error,
  ): Promise<boolean> {
    if (this.busy()) return false;
    if (active) this.activatingPackId.set(template.id);
    try {
      const updated = await this.run(
        () =>
          firstValueFrom(
            this.packs.updateTemplate(template.id, {
              serviceId: template.serviceId,
              sessionCount: template.sessionCount,
              validityDays: template.validityDays,
              active,
              version: template.version,
            }),
          ),
        targetError,
        async (error) => {
          if (!(error instanceof HttpErrorResponse) || error.status !== 412) return;
          if (targetError === this.deactivationError) {
            await this.refreshDeactivation();
            return;
          }
          if (await this.reloadPackTemplates())
            targetError.set(
              'Este pack foi alterado entretanto. A lista foi atualizada; tente novamente.',
            );
        },
      );
      if (updated) {
        await this.load();
        return true;
      }
      return false;
    } finally {
      if (this.activatingPackId() === template.id) this.activatingPackId.set(null);
    }
  }

  // A 412 means the template changed elsewhere: reload so the next save uses the fresh version.
  private async reloadPackTemplates(): Promise<boolean> {
    try {
      const templates = await firstValueFrom(this.packs.templates());
      this.packTemplatesFailed.set(false);
      this.packTemplates.set(templates);
      const editing = this.packEditing();
      const fresh = editing ? templates.find((x) => x.id === editing.id) : undefined;
      if (fresh) this.packEditing.set(fresh);
      return true;
    } catch {
      return false;
    }
  }

  private errorRefFor(targetError: typeof this.error): typeof this.errorRef {
    if (targetError === this.formError) return this.formErrorRef;
    if (targetError === this.packFormError) return this.packFormErrorRef;
    if (targetError === this.deactivationError) return this.deactivationErrorRef;
    return this.errorRef;
  }

  private async run<T>(
    action: () => Promise<T>,
    targetError = this.error,
    onError?: (error: unknown) => void | Promise<void>,
  ): Promise<T | null> {
    if (this.busy()) return null;
    this.busy.set(true);
    const targetRef = this.errorRefFor(targetError);
    targetError.set('');
    targetRef.set(null);
    try {
      return await action();
    } catch (error) {
      const details = errorDetails(error);
      targetError.set(details.message);
      targetRef.set(details.reference);
      await onError?.(error);
      return null;
    } finally {
      this.busy.set(false);
    }
  }
}
