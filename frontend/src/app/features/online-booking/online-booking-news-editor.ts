import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  inject,
  OnInit,
  signal,
} from '@angular/core';
import {
  AbstractControl,
  FormBuilder,
  ReactiveFormsModule,
  ValidationErrors,
} from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import { Dialog } from '../../shared/dialog';
import { LoadError } from '../../shared/load-error';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import {
  OnlineBookingApi,
  OnlineBookingNewsItem,
  OnlineBookingNewsStatus,
} from './online-booking-api';

const NEWS_STATUS_META: Readonly<
  Record<OnlineBookingNewsStatus, { label: string; tone: 'neutral' | 'success' | 'warning' }>
> = {
  Draft: { label: 'Rascunho', tone: 'neutral' },
  Published: { label: 'Publicada', tone: 'success' },
  Withdrawn: { label: 'Retirada', tone: 'warning' },
};

function trimmedRequired(maxLength: number) {
  return (control: AbstractControl<string>): ValidationErrors | null => {
    const trimmed = (control.value ?? '').trim();
    if (!trimmed) return { required: true };
    if (trimmed.length > maxLength) return { maxlength: { requiredLength: maxLength } };
    return null;
  };
}

/** Backoffice leader editor for public establishment news (draft, preview, publish, withdraw). */
@Component({
  selector: 'gf-online-booking-news-editor',
  imports: [ReactiveFormsModule, Dialog, LoadError, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section gfCard class="flex flex-col gap-5 p-5 md:p-6" aria-labelledby="public-news-title">
      <div class="flex flex-wrap items-start justify-between gap-3 border-b border-line pb-4">
        <div>
          <h2 id="public-news-title" class="m-0 text-lg font-semibold">Novidades</h2>
          <p class="m-0 mt-1 text-sm text-muted">
            Publique avisos, horários especiais ou novidades na página pública. Rascunhos e
            publicações retiradas nunca são visíveis ao público.
          </p>
        </div>
        @if (loaded() && !editorOpen()) {
          <button gfButton variant="secondary" type="button" (click)="startCreate()">
            Nova novidade
          </button>
        }
      </div>

      @if (loading()) {
        <p class="m-0 text-sm text-muted" role="status">A carregar novidades…</p>
      } @else if (!loaded() && loadError()) {
        <gf-load-error (retry)="loadNews()">{{ loadError() }}</gf-load-error>
      } @else {
        @if (actionError()) {
          <gf-alert tone="danger">
            {{ actionError() }}
            @if (needsReload()) {
              <button
                gfButton
                variant="secondary"
                type="button"
                class="mt-2 block"
                [disabled]="busy()"
                (click)="loadNews()"
              >
                Atualizar novidades
              </button>
            }
          </gf-alert>
        }
        @if (notice()) {
          <gf-alert tone="success">{{ notice() }}</gf-alert>
        }

        @if (editorOpen()) {
          <form
            [formGroup]="form"
            (ngSubmit)="saveDraft()"
            class="flex flex-col gap-4 rounded-md border border-line bg-subtle p-4 sm:p-5"
            aria-labelledby="news-editor-heading"
          >
            <div class="flex flex-wrap items-center justify-between gap-2">
              <h3 id="news-editor-heading" class="m-0 text-base font-semibold text-ink">
                {{ editingItem() ? 'Editar rascunho' : 'Novo rascunho de novidade' }}
              </h3>
              <button
                gfButton
                variant="quiet"
                type="button"
                [disabled]="busy()"
                (click)="toggleEditorPreview()"
              >
                {{ editorPreviewOpen() ? 'Ocultar pré-visualização' : 'Pré-visualizar' }}
              </button>
            </div>

            <label class="flex flex-col gap-1 text-sm font-medium">
              Título
              <input
                gfField
                maxlength="120"
                formControlName="title"
                aria-describedby="news-title-help"
                [attr.aria-invalid]="
                  form.controls.title.touched && form.controls.title.invalid ? 'true' : null
                "
                placeholder="Ex.: Horário especial de Natal"
              />
              <span id="news-title-help" class="text-xs font-normal text-muted">
                {{ form.controls.title.value.trim().length }} / 120 caracteres.
              </span>
              @if (form.controls.title.touched && form.controls.title.invalid) {
                <span class="text-xs text-danger"> Indique um título com 1 a 120 caracteres. </span>
              }
            </label>

            <label class="flex flex-col gap-1 text-sm font-medium">
              Texto
              <textarea
                gfField
                rows="4"
                maxlength="2000"
                formControlName="body"
                aria-describedby="news-body-help"
                [attr.aria-invalid]="
                  form.controls.body.touched && form.controls.body.invalid ? 'true' : null
                "
                placeholder="Escreva a novidade em texto simples…"
              ></textarea>
              <span id="news-body-help" class="text-xs font-normal text-muted">
                Texto simples com quebras de linha. {{ form.controls.body.value.trim().length }} /
                2000 caracteres.
              </span>
              @if (form.controls.body.touched && form.controls.body.invalid) {
                <span class="text-xs text-danger"> Indique um texto com 1 a 2000 caracteres. </span>
              }
            </label>

            @if (editorPreviewOpen()) {
              <figure
                aria-labelledby="news-draft-preview-title"
                class="m-0 flex flex-col gap-2 rounded-md border border-line bg-surface p-4"
              >
                <figcaption id="news-draft-preview-title" class="text-xs font-medium text-muted">
                  Pré-visualização local · Apenas texto simples (não publicado)
                </figcaption>
                <p class="m-0 text-base font-semibold wrap-anywhere text-ink">
                  {{ form.controls.title.value.trim() || 'Título da novidade' }}
                </p>
                <p
                  class="m-0 text-sm leading-relaxed wrap-anywhere whitespace-pre-line text-muted"
                  [textContent]="
                    form.controls.body.value.trim() || 'O texto da novidade aparece aqui.'
                  "
                ></p>
              </figure>
            }

            <div class="flex flex-wrap items-center justify-end gap-2 pt-1">
              <button
                gfButton
                variant="quiet"
                type="button"
                [disabled]="busy()"
                (click)="cancelEditor()"
              >
                Cancelar
              </button>
              <button gfButton variant="secondary" type="submit" [disabled]="busy()">
                {{
                  busy() ? 'A guardar…' : editingItem() ? 'Guardar alterações' : 'Guardar rascunho'
                }}
              </button>
            </div>
          </form>
        }

        @if (items().length) {
          <div class="flex flex-col gap-3">
            @for (item of items(); track item.id) {
              <article gfCard class="flex flex-col gap-3 p-4 sm:p-5">
                <div class="flex flex-wrap items-start justify-between gap-2">
                  <div class="min-w-0 flex-1">
                    <div class="flex flex-wrap items-center gap-2">
                      <h3 class="m-0 text-base font-semibold wrap-anywhere text-ink">
                        {{ item.title }}
                      </h3>
                      <gf-badge [tone]="statusMeta[item.status].tone">
                        {{ statusMeta[item.status].label }}
                      </gf-badge>
                    </div>
                    @if (item.publishedAt; as publishedAt) {
                      <p class="m-0 mt-1 text-xs text-muted">
                        Publicada em
                        <time [attr.datetime]="publishedAt">{{ formatDate(publishedAt) }}</time>
                      </p>
                    }
                  </div>
                  <div class="flex flex-wrap items-center gap-2">
                    <button
                      gfButton
                      variant="quiet"
                      type="button"
                      [disabled]="busy()"
                      (click)="toggleItemPreview(item.id)"
                    >
                      {{
                        previewItemId() === item.id ? 'Ocultar pré-visualização' : 'Pré-visualizar'
                      }}
                    </button>
                    @if (item.status !== 'Published') {
                      <button
                        gfButton
                        variant="secondary"
                        type="button"
                        [disabled]="busy()"
                        (click)="startEdit(item)"
                      >
                        Editar
                      </button>
                      <button
                        gfButton
                        variant="secondary"
                        type="button"
                        [disabled]="busy()"
                        (click)="requestPublish(item)"
                      >
                        Publicar
                      </button>
                    } @else {
                      <button
                        gfButton
                        variant="secondary"
                        type="button"
                        [disabled]="busy()"
                        (click)="requestWithdraw(item)"
                      >
                        Retirar
                      </button>
                    }
                  </div>
                </div>

                <p
                  class="m-0 text-sm leading-relaxed wrap-anywhere whitespace-pre-line text-muted"
                  [textContent]="item.body"
                ></p>

                @if (previewItemId() === item.id) {
                  <figure
                    [attr.aria-labelledby]="'news-item-preview-' + item.id"
                    class="m-0 flex flex-col gap-2 rounded-md border border-line bg-subtle p-4"
                  >
                    <figcaption
                      [id]="'news-item-preview-' + item.id"
                      class="text-xs font-medium text-muted"
                    >
                      Pré-visualização local · Página pública ({{ statusMeta[item.status].label }})
                    </figcaption>
                    <p class="m-0 text-base font-semibold wrap-anywhere text-ink">
                      {{ item.title }}
                    </p>
                    <p
                      class="m-0 text-sm leading-relaxed wrap-anywhere whitespace-pre-line text-ink"
                      [textContent]="item.body"
                    ></p>
                  </figure>
                }
              </article>
            }
          </div>
        } @else {
          <gf-empty-state
            title="Ainda não há novidades"
            description="Crie um rascunho para publicar avisos ou novidades na página pública."
          />
        }
      }
    </section>

    @if (pendingAction(); as pending) {
      <gf-dialog
        [title]="pending.action === 'publish' ? 'Publicar novidade' : 'Retirar novidade'"
        (closed)="pendingAction.set(null)"
      >
        <p class="m-0 text-sm text-ink">
          @if (pending.action === 'publish') {
            Publicar «{{ pending.item.title }}»? A novidade fica visível na página pública de
            imediato.
          } @else {
            Retirar «{{ pending.item.title }}»? A novidade deixa de estar visível na página pública.
          }
        </p>
        <div class="mt-4 flex flex-wrap justify-end gap-2">
          <button
            gfButton
            variant="secondary"
            type="button"
            [disabled]="busy()"
            (click)="pendingAction.set(null)"
          >
            Cancelar
          </button>
          <button
            gfButton
            [variant]="pending.action === 'publish' ? 'primary' : 'danger'"
            type="button"
            [disabled]="busy()"
            (click)="confirmPendingAction()"
          >
            {{ pending.action === 'publish' ? 'Publicar' : 'Retirar' }}
          </button>
        </div>
      </gf-dialog>
    }
  `,
})
export class OnlineBookingNewsEditor implements OnInit {
  private readonly api = inject(OnlineBookingApi);
  private readonly fb = inject(FormBuilder);
  private readonly destroyRef = inject(DestroyRef);
  private readonly session = inject(Session);
  private newsLoadSeq = 0;
  private mutationSeq = 0;

  protected readonly statusMeta = NEWS_STATUS_META;
  protected readonly items = signal<OnlineBookingNewsItem[]>([]);
  protected readonly loading = signal(true);
  protected readonly loaded = signal(false);
  protected readonly loadError = signal<string | null>(null);
  protected readonly actionError = signal<string | null>(null);
  protected readonly needsReload = signal(false);
  protected readonly notice = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly editorOpen = signal(false);
  protected readonly editingItem = signal<OnlineBookingNewsItem | null>(null);
  protected readonly editorPreviewOpen = signal(false);
  protected readonly previewItemId = signal<string | null>(null);
  protected readonly pendingAction = signal<{
    item: OnlineBookingNewsItem;
    action: 'publish' | 'withdraw';
  } | null>(null);

  protected readonly form = this.fb.nonNullable.group({
    title: ['', [trimmedRequired(120)]],
    body: ['', [trimmedRequired(2000)]],
  });

  async ngOnInit(): Promise<void> {
    await this.loadNews();
  }

  private isActiveContext(epoch: number): boolean {
    return !this.destroyRef.destroyed && this.session.contextEpoch() === epoch;
  }

  private isCurrentLoad(seq: number, epoch: number): boolean {
    return seq === this.newsLoadSeq && this.isActiveContext(epoch);
  }

  protected async loadNews(): Promise<void> {
    if (!this.api.news) {
      this.loading.set(false);
      this.loaded.set(true);
      return;
    }
    const epoch = this.session.contextEpoch();
    const seq = ++this.newsLoadSeq;
    this.loading.set(true);
    this.loadError.set(null);
    this.actionError.set(null);
    this.needsReload.set(false);
    try {
      const list = await firstValueFrom(this.api.news());
      if (!this.isCurrentLoad(seq, epoch)) return;
      this.items.set(list ?? []);
      this.loaded.set(true);
      const currentEdit = this.editingItem();
      if (currentEdit) {
        const refreshed = (list ?? []).find((n) => n.id === currentEdit.id);
        if (refreshed && refreshed.status !== 'Published') {
          this.editingItem.set(refreshed);
          this.form.reset({ title: refreshed.title, body: refreshed.body });
        } else {
          this.editingItem.set(null);
          this.editorOpen.set(false);
        }
      }
    } catch (error) {
      if (!this.isCurrentLoad(seq, epoch)) return;
      this.loaded.set(false);
      this.loadError.set(errorMessage(error));
    } finally {
      if (!this.destroyRef.destroyed && seq === this.newsLoadSeq) this.loading.set(false);
    }
  }

  protected startCreate(): void {
    this.actionError.set(null);
    this.needsReload.set(false);
    this.notice.set(null);
    this.editingItem.set(null);
    this.form.reset({ title: '', body: '' });
    this.editorPreviewOpen.set(false);
    this.editorOpen.set(true);
  }

  protected startEdit(item: OnlineBookingNewsItem): void {
    if (item.status === 'Published') return;
    this.actionError.set(null);
    this.needsReload.set(false);
    this.notice.set(null);
    this.editingItem.set(item);
    this.form.reset({ title: item.title, body: item.body });
    this.editorPreviewOpen.set(false);
    this.editorOpen.set(true);
  }

  protected cancelEditor(): void {
    this.editingItem.set(null);
    this.editorOpen.set(false);
    this.editorPreviewOpen.set(false);
    this.form.reset({ title: '', body: '' });
  }

  protected toggleEditorPreview(): void {
    this.editorPreviewOpen.update((open) => !open);
  }

  protected toggleItemPreview(id: string): void {
    this.previewItemId.update((current) => (current === id ? null : id));
  }

  protected async saveDraft(): Promise<void> {
    this.form.markAllAsTouched();
    if (this.form.invalid || this.busy()) return;
    const title = this.form.controls.title.value.trim();
    const body = this.form.controls.body.value.trim();
    const editing = this.editingItem();
    const epoch = this.session.contextEpoch();
    const seq = ++this.mutationSeq;
    this.busy.set(true);
    this.actionError.set(null);
    this.needsReload.set(false);
    this.notice.set(null);
    try {
      if (editing) {
        const updated = await firstValueFrom(
          this.api.updateNews(editing.id, { title, body, version: editing.version }),
        );
        if (!this.isActiveContext(epoch)) return;
        this.upsertItem(updated);
        this.notice.set('Novidade guardada.');
      } else {
        const created = await firstValueFrom(this.api.createNews({ title, body }));
        if (!this.isActiveContext(epoch)) return;
        this.items.update((list) => [created, ...list]);
        this.notice.set('Rascunho criado.');
      }
      this.cancelEditor();
    } catch (error) {
      if (!this.isActiveContext(epoch)) return;
      this.handleMutationError(error);
    } finally {
      if (!this.destroyRef.destroyed && seq === this.mutationSeq) this.busy.set(false);
    }
  }

  protected requestPublish(item: OnlineBookingNewsItem): void {
    if (this.busy() || item.status === 'Published') return;
    this.pendingAction.set({ item, action: 'publish' });
  }

  protected requestWithdraw(item: OnlineBookingNewsItem): void {
    if (this.busy() || item.status !== 'Published') return;
    this.pendingAction.set({ item, action: 'withdraw' });
  }

  protected async confirmPendingAction(): Promise<void> {
    const pending = this.pendingAction();
    if (!pending || this.busy()) return;
    this.pendingAction.set(null);
    if (pending.action === 'publish') await this.publish(pending.item);
    else await this.withdraw(pending.item);
  }

  protected async publish(item: OnlineBookingNewsItem): Promise<void> {
    if (this.busy() || item.status === 'Published') return;
    const epoch = this.session.contextEpoch();
    const seq = ++this.mutationSeq;
    this.busy.set(true);
    this.actionError.set(null);
    this.needsReload.set(false);
    this.notice.set(null);
    try {
      const updated = await firstValueFrom(this.api.publishNews(item.id, item.version));
      if (!this.isActiveContext(epoch)) return;
      this.upsertItem(updated);
      if (this.editingItem()?.id === item.id) this.cancelEditor();
      this.notice.set('Novidade publicada.');
    } catch (error) {
      if (!this.isActiveContext(epoch)) return;
      this.handleMutationError(error);
    } finally {
      if (!this.destroyRef.destroyed && seq === this.mutationSeq) this.busy.set(false);
    }
  }

  protected async withdraw(item: OnlineBookingNewsItem): Promise<void> {
    if (this.busy() || item.status !== 'Published') return;
    const epoch = this.session.contextEpoch();
    const seq = ++this.mutationSeq;
    this.busy.set(true);
    this.actionError.set(null);
    this.needsReload.set(false);
    this.notice.set(null);
    try {
      const updated = await firstValueFrom(this.api.withdrawNews(item.id, item.version));
      if (!this.isActiveContext(epoch)) return;
      this.upsertItem(updated);
      this.notice.set('Publicação retirada.');
    } catch (error) {
      if (!this.isActiveContext(epoch)) return;
      this.handleMutationError(error);
    } finally {
      if (!this.destroyRef.destroyed && seq === this.mutationSeq) this.busy.set(false);
    }
  }

  protected formatDate(iso: string): string {
    try {
      return new Intl.DateTimeFormat('pt-PT', {
        day: '2-digit',
        month: '2-digit',
        year: 'numeric',
        hour: '2-digit',
        minute: '2-digit',
      }).format(new Date(iso));
    } catch {
      return iso;
    }
  }

  private upsertItem(updated: OnlineBookingNewsItem): void {
    this.items.update((list) => {
      const idx = list.findIndex((item) => item.id === updated.id);
      if (idx === -1) return [updated, ...list];
      const next = [...list];
      next[idx] = updated;
      return next;
    });
  }

  private handleMutationError(error: unknown): void {
    if (error instanceof HttpErrorResponse && [404, 409, 412].includes(error.status)) {
      this.needsReload.set(true);
    }
    this.actionError.set(errorMessage(error));
  }
}
