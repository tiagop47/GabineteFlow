import {
  ChangeDetectionStrategy,
  Component,
  OnInit,
  computed,
  inject,
  signal,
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
import { catchError, firstValueFrom, of } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { euros } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { Article, ArticleFamily, ArticleKind, Service } from '../../core/models';
import { Dialog } from '../../shared/dialog';
import { Icon } from '../../shared/icon';
import { ListPages, paged } from '../../shared/paged';
import { PageHeader } from '../../shared/ui/page-header';
import { UiAlert, UiEmptyState, UiField, UiSkeleton, UiTable } from '../../shared/ui/primitives';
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
    ReactiveFormsModule,
    FormsModule,
    RouterLink,
    Dialog,
    Icon,
    ListPages,
    PageHeader,
    UiAlert,
    UiEmptyState,
    UiField,
    UiSkeleton,
    UiTable,
  ],
  templateUrl: './articles.html',
  styleUrl: './sales.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Articles implements OnInit {
  private readonly api = inject(ClinicApi);
  private readonly packs = inject(SessionPacksApi);

  protected readonly euros = euros;
  protected readonly loading = signal(true);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly formError = signal('');
  protected readonly notice = signal('');
  protected readonly articles = signal<Article[]>([]);
  protected readonly families = signal<ArticleFamily[]>([]);
  protected readonly initialLoading = computed(
    () => this.loading() && !this.articles().length && !this.families().length,
  );
  protected readonly refreshing = computed(
    () => this.loading() && (this.articles().length > 0 || this.families().length > 0),
  );
  protected readonly xdAvailable = signal(false);
  protected readonly articleConflict = signal<'reload' | 'confirm' | null>(null);
  protected readonly editing = signal<Article | null>(null);
  protected readonly formOpen = signal(false);
  protected readonly familyName = signal('');
  protected readonly familyParent = signal('');

  protected readonly packTemplates = signal<SessionPackTemplate[]>([]);
  protected readonly packTemplatesFailed = signal(false);
  protected readonly services = signal<Service[]>([]);
  protected readonly packFormOpen = signal(false);
  protected readonly packEditing = signal<SessionPackTemplate | null>(null);
  protected readonly packFormError = signal('');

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

  protected readonly packForm = inject(FormBuilder).group({
    articleId: ['', Validators.required],
    sessionCount: [10, [Validators.required, Validators.min(1), Validators.max(200), integer]],
    serviceId: [''],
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
    price: [0, [Validators.required, Validators.min(0), Validators.max(999999.99)]],
    taxRate: [23, [Validators.required, Validators.min(0), Validators.max(100)]],
    kind: ['Product' as ArticleKind, Validators.required],
    familyId: [''],
  });

  ngOnInit(): void {
    void this.load();
    this.api.capabilities().subscribe({
      next: (capabilities) => this.xdAvailable.set(capabilities.customerRead),
      error: () => this.xdAvailable.set(false),
    });
  }

  protected async load(): Promise<void> {
    this.loading.set(true);
    await this.run(async () => {
      // The catalog stays usable even if the packs endpoints are not reachable yet, but a
      // failed read is shown as an error: an empty list would hide real templates.
      const [families, articles, packTemplates, services] = await Promise.all([
        firstValueFrom(this.api.articleFamilies()),
        firstValueFrom(this.api.articles()),
        firstValueFrom(this.packs.templates()).then(
          (templates) => ({ failed: false, templates }),
          () => ({ failed: true, templates: [] as SessionPackTemplate[] }),
        ),
        firstValueFrom(this.api.services().pipe(catchError(() => of([])))),
      ]);
      this.families.set(families);
      this.articles.set(articles);
      this.packTemplatesFailed.set(packTemplates.failed);
      this.packTemplates.set(packTemplates.templates);
      this.services.set(services);
    });
    this.loading.set(false);
  }

  protected familyLabel(id: string | null | undefined): string {
    return this.activeFamilies().find((x) => x.id === id)?.label ?? '—';
  }

  protected openForm(article: Article | null): void {
    this.formError.set('');
    this.articleConflict.set(null);
    this.editing.set(article);
    this.form.reset({
      name: article?.name ?? '',
      code: article?.code ?? '',
      price: article?.price ?? 0,
      taxRate: article?.taxRate ?? 23,
      kind: article?.kind ?? 'Product',
      familyId: article?.familyId ?? '',
    });
    this.formOpen.set(true);
  }

  protected async save(confirmConflict = false): Promise<void> {
    const conflict = this.articleConflict();
    if (
      this.form.invalid ||
      this.busy() ||
      conflict === 'reload' ||
      (conflict === 'confirm' && !confirmConflict)
    )
      return;
    const value = this.form.getRawValue();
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
      this.formOpen.set(false);
      this.notice.set(`Artigo «${saved.name}» guardado.`);
      await this.load();
    }
  }

  protected async setActive(article: Article, active: boolean): Promise<void> {
    if (this.busy()) return;
    const updated = await this.run(
      () => firstValueFrom(this.api.setArticleActive(article.id, active, article.version)),
      this.error,
      async (error) => {
        if (!(error instanceof HttpErrorResponse) || error.status !== 412) return;
        try {
          this.articles.set(await firstValueFrom(this.api.articles()));
          this.error.set('Este artigo foi alterado entretanto. Confira o estado atualizado.');
        } catch (reloadError) {
          this.error.set(errorMessage(reloadError));
        }
      },
    );
    if (updated) await this.load();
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
        return;
      }
      this.editing.set(latest);
      this.articleConflict.set('confirm');
      this.formError.set('');
    } catch (error) {
      this.formError.set(errorMessage(error));
    }
  }

  protected async addFamily(): Promise<void> {
    const name = this.familyName().trim();
    if (!name || this.busy()) return;
    const saved = await this.run(() =>
      firstValueFrom(this.api.createArticleFamily({ name, parentId: this.familyParent() || null })),
    );
    if (saved) {
      this.familyName.set('');
      this.familyParent.set('');
      await this.load();
    }
  }

  protected async removeFamily(family: ArticleFamily): Promise<void> {
    if (this.busy()) return;
    let removed = false;
    await this.run(async () => {
      await firstValueFrom(this.api.deactivateArticleFamily(family.id));
      removed = true;
    });
    if (removed) await this.load();
  }

  protected async importFromXd(): Promise<void> {
    if (this.busy()) return;
    this.notice.set('');
    const result = await this.run(() => firstValueFrom(this.api.importXdArticles()));
    if (result) {
      this.notice.set(
        `Importação do XD concluída: ${result.importedArticles} artigos novos, ${result.updatedArticles} atualizados, ${result.skipped} ignorados.`,
      );
      await this.load();
    }
  }

  protected packServiceName(template: SessionPackTemplate): string {
    return template.serviceName ?? 'Qualquer serviço';
  }

  protected openPackForm(template: SessionPackTemplate | null): void {
    this.packFormError.set('');
    this.packEditing.set(template);
    this.packForm.reset({
      articleId: template?.articleId ?? '',
      sessionCount: template?.sessionCount ?? 10,
      serviceId: template?.serviceId ?? '',
      validityDays: template?.validityDays ?? null,
      active: template?.active ?? true,
    });
    if (template) this.packForm.controls.articleId.disable();
    else this.packForm.controls.articleId.enable();
    this.packFormOpen.set(true);
  }

  protected async savePack(): Promise<void> {
    if (this.packForm.invalid || this.busy()) return;
    const value = this.packForm.getRawValue();
    const sessionCount = Number(value.sessionCount);
    const validityDays = value.validityDays ? Number(value.validityDays) : null;
    const serviceId = value.serviceId || null;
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
      this.packFormOpen.set(false);
      this.notice.set(`Pack de sessões de «${saved.articleName}» guardado.`);
      await this.load();
    }
  }

  protected async togglePackActive(template: SessionPackTemplate): Promise<void> {
    if (this.busy()) return;
    const updated = await this.run(
      () =>
        firstValueFrom(
          this.packs.updateTemplate(template.id, {
            serviceId: template.serviceId,
            sessionCount: template.sessionCount,
            validityDays: template.validityDays,
            active: !template.active,
            version: template.version,
          }),
        ),
      this.error,
      async (error) => {
        if (!(error instanceof HttpErrorResponse) || error.status !== 412) return;
        if (await this.reloadPackTemplates())
          this.error.set(
            'Este pack foi alterado entretanto. A lista foi atualizada; tente novamente.',
          );
      },
    );
    if (updated) await this.load();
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

  private async run<T>(
    action: () => Promise<T>,
    targetError = this.error,
    onError?: (error: unknown) => void | Promise<void>,
  ): Promise<T | null> {
    if (this.busy()) return null;
    this.busy.set(true);
    targetError.set('');
    try {
      return await action();
    } catch (error) {
      targetError.set(errorMessage(error));
      await onError?.(error);
      return null;
    } finally {
      this.busy.set(false);
    }
  }
}
