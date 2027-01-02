import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, inject, OnInit, signal } from '@angular/core';
import {
  AbstractControl,
  FormBuilder,
  ReactiveFormsModule,
  ValidationErrors,
} from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { Session } from '../../core/auth';
import { injectClinicOperation } from '../../core/clinic-operation';
import { dateTimeLabel } from '../../core/clinic-time';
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
  templateUrl: './online-booking-news-editor.html',
})
export class OnlineBookingNewsEditor implements OnInit {
  private readonly api = inject(OnlineBookingApi);
  private readonly fb = inject(FormBuilder);
  private readonly session = inject(Session);
  private readonly newsOp = injectClinicOperation();
  private readonly mutationOp = injectClinicOperation();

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

  ngOnInit(): void {
    void this.loadNews();
  }

  protected async loadNews(): Promise<void> {
    if (!this.api.news) {
      this.loading.set(false);
      this.loaded.set(true);
      return;
    }
    const op = this.newsOp.begin();
    this.loading.set(true);
    this.loadError.set(null);
    this.actionError.set(null);
    this.needsReload.set(false);
    try {
      const list = await firstValueFrom(this.api.news());
      if (!op.current()) return;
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
      if (!op.current()) return;
      this.loaded.set(false);
      this.loadError.set(errorMessage(error));
    } finally {
      if (op.ownsBusy()) this.loading.set(false);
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
    const op = this.mutationOp.begin();
    this.busy.set(true);
    this.actionError.set(null);
    this.needsReload.set(false);
    this.notice.set(null);
    try {
      if (editing) {
        const updated = await firstValueFrom(
          this.api.updateNews(editing.id, { title, body, version: editing.version }),
        );
        if (!op.current()) return;
        this.upsertItem(updated);
        this.notice.set('Novidade guardada.');
      } else {
        const created = await firstValueFrom(this.api.createNews({ title, body }));
        if (!op.current()) return;
        this.items.update((list) => [created, ...list]);
        this.notice.set('Rascunho criado.');
      }
      this.cancelEditor();
    } catch (error) {
      if (!op.current()) return;
      this.handleMutationError(error);
    } finally {
      if (op.ownsBusy()) this.busy.set(false);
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
    const op = this.mutationOp.begin();
    this.busy.set(true);
    this.actionError.set(null);
    this.needsReload.set(false);
    this.notice.set(null);
    try {
      const updated = await firstValueFrom(this.api.publishNews(item.id, item.version));
      if (!op.current()) return;
      this.upsertItem(updated);
      if (this.editingItem()?.id === item.id) this.cancelEditor();
      this.notice.set('Novidade publicada.');
    } catch (error) {
      if (!op.current()) return;
      this.handleMutationError(error);
    } finally {
      if (op.ownsBusy()) this.busy.set(false);
    }
  }

  protected async withdraw(item: OnlineBookingNewsItem): Promise<void> {
    if (this.busy() || item.status !== 'Published') return;
    const op = this.mutationOp.begin();
    this.busy.set(true);
    this.actionError.set(null);
    this.needsReload.set(false);
    this.notice.set(null);
    try {
      const updated = await firstValueFrom(this.api.withdrawNews(item.id, item.version));
      if (!op.current()) return;
      this.upsertItem(updated);
      this.notice.set('Publicação retirada.');
    } catch (error) {
      if (!op.current()) return;
      this.handleMutationError(error);
    } finally {
      if (op.ownsBusy()) this.busy.set(false);
    }
  }

  protected formatDate(iso: string): string {
    try {
      return dateTimeLabel(iso, this.session.timeZone());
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
