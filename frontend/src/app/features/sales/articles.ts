import {
  ChangeDetectionStrategy,
  Component,
  OnInit,
  computed,
  inject,
  signal,
} from '@angular/core';
import { FormBuilder, FormsModule, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { euros } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { Article, ArticleFamily, ArticleKind } from '../../core/models';
import { Dialog } from '../../shared/dialog';
import { Icon } from '../../shared/icon';
import { ListPages, paged } from '../../shared/paged';
import { PageHeader } from '../../shared/ui/page-header';
import { UiAlert, UiEmptyState, UiField, UiSkeleton } from '../../shared/ui/primitives';

const plain = (text: string) => text.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();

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
  ],
  templateUrl: './articles.html',
  styleUrl: './sales.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Articles implements OnInit {
  private readonly api = inject(ClinicApi);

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
  protected readonly editing = signal<Article | null>(null);
  protected readonly formOpen = signal(false);
  protected readonly familyName = signal('');
  protected readonly familyParent = signal('');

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
      const [families, articles] = await Promise.all([
        firstValueFrom(this.api.articleFamilies()),
        firstValueFrom(this.api.articles()),
      ]);
      this.families.set(families);
      this.articles.set(articles);
    });
    this.loading.set(false);
  }

  protected familyLabel(id: string | null | undefined): string {
    return this.activeFamilies().find((x) => x.id === id)?.label ?? '—';
  }

  protected openForm(article: Article | null): void {
    this.formError.set('');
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

  protected async save(): Promise<void> {
    if (this.form.invalid || this.busy()) return;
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
    );
    if (saved) {
      this.formOpen.set(false);
      this.notice.set(`Artigo «${saved.name}» guardado.`);
      await this.load();
    }
  }

  protected async setActive(article: Article, active: boolean): Promise<void> {
    if (this.busy()) return;
    const updated = await this.run(() =>
      firstValueFrom(this.api.setArticleActive(article.id, active, article.version)),
    );
    if (updated) await this.load();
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

  private async run<T>(action: () => Promise<T>, targetError = this.error): Promise<T | null> {
    if (this.busy()) return null;
    this.busy.set(true);
    targetError.set('');
    try {
      return await action();
    } catch (error) {
      targetError.set(errorMessage(error));
      return null;
    } finally {
      this.busy.set(false);
    }
  }
}
