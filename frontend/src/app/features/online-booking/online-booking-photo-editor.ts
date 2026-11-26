import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  OnInit,
  computed,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Observable, firstValueFrom } from 'rxjs';
import { errorMessage } from '../../core/errors';
import { Dialog } from '../../shared/dialog';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import {
  OnlineBookingApi,
  OnlineBookingPhotoState,
  PublicPractitioner,
} from './online-booking-api';
import { imageSize } from './image-size';
import { preparePublicPhoto } from './prepare-public-photo';

@Component({
  selector: 'gf-online-booking-photo-editor',
  imports: [Dialog, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <gf-dialog
      [title]="'Fotografia de ' + person().name"
      [busy]="saving() || preparing()"
      (closed)="close()"
    >
      @if (confirmDiscard()) {
        <p>Descartar as alterações à fotografia?</p>
        <div class="flex flex-wrap justify-end gap-2">
          <button gfButton (click)="confirmDiscard.set(false)">Continuar a editar</button>
          <button gfButton variant="danger" (click)="closed.emit()">Descartar e fechar</button>
        </div>
      } @else if (loading()) {
        <p role="status">A carregar fotografia…</p>
      } @else if (original()) {
        <div class="flex flex-col gap-4">
          <p class="m-0 text-sm text-muted">
            A fotografia só fica visível após guardar com a publicação ativada.
            @if (kind() === 'equipment') {
              O equipamento também tem de estar visível na página pública.
            } @else {
              Os horários publicados continuam a controlar a disponibilidade do profissional.
            }
          </p>
          @if (preview(); as image) {
            <img
              [src]="image"
              alt="Pré-visualização da fotografia"
              class="max-h-64 w-full rounded-sm object-contain"
            />
          }
          <label class="flex flex-col gap-1 text-sm font-medium">
            Escolher fotografia
            <input
              gfField
              type="file"
              accept="image/jpeg,image/png,image/webp"
              [disabled]="saving() || preparing()"
              (change)="chooseFile($event)"
              aria-describedby="photo-help"
            />
          </label>
          <p id="photo-help" class="m-0 text-sm text-muted">
            JPEG, PNG ou WebP até 10 MiB. A imagem é reduzida e os metadados são removidos antes da
            publicação.
            @if (kind() === 'equipment') {
              Para equipamentos, recomenda-se formato 4:3 ou 16:9, mínimo de 1200 px de largura, luz
              natural e sem pessoas.
            }
          </p>
          @if (sizeWarning(); as warning) {
            <gf-alert tone="warning">{{ warning }}</gf-alert>
          }
          @if (preparing()) {
            <p role="status">A preparar fotografia…</p>
          }
          <label class="flex min-h-10 items-center gap-2 text-sm">
            <input
              type="checkbox"
              class="size-5 accent-brand-700"
              [checked]="published()"
              [disabled]="!image() || saving() || preparing()"
              (change)="published.set($any($event.target).checked)"
            />
            Mostrar fotografia na página pública
          </label>
          <div class="flex flex-wrap justify-end gap-2">
            @if (image()) {
              <button gfButton [disabled]="saving() || preparing()" (click)="remove()">
                Remover fotografia
              </button>
            }
            <button gfButton [disabled]="saving() || preparing()" (click)="close()">
              Cancelar
            </button>
            <button
              gfButton
              variant="primary"
              [disabled]="saving() || preparing() || !dirty() || stale()"
              (click)="save()"
            >
              {{ saving() ? 'A guardar…' : 'Guardar fotografia' }}
            </button>
          </div>
        </div>
      } @else {
        @if (!equipmentUnavailable()) {
          <button gfButton (click)="load()">Tentar carregar novamente</button>
        } @else {
          <button gfButton (click)="close()">Fechar</button>
        }
      }
      @if (error()) {
        <gf-alert tone="danger">{{ error() }}</gf-alert>
      }
      @if (stale()) {
        <p class="text-sm text-muted">
          A fotografia foi alterada noutra sessão. A sua pré-visualização foi conservada. Feche e
          volte a abrir para consultar a versão atual.
        </p>
      }
    </gf-dialog>
  `,
})
export class OnlineBookingPhotoEditor implements OnInit {
  readonly person = input.required<PublicPractitioner>();
  readonly kind = input<'practitioner' | 'equipment'>('practitioner');
  readonly closed = output<void>();
  readonly saved = output<OnlineBookingPhotoState>();
  private readonly api = inject(OnlineBookingApi);
  private readonly destroy = inject(DestroyRef);
  protected readonly original = signal<OnlineBookingPhotoState | null>(null);
  protected readonly image = signal<string | null>(null);
  protected readonly published = signal(false);
  protected readonly loading = signal(true);
  protected readonly preparing = signal(false);
  protected readonly saving = signal(false);
  protected readonly stale = signal(false);
  protected readonly confirmDiscard = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly sizeWarning = signal<string | null>(null);
  protected readonly equipmentUnavailable = signal(false);
  protected readonly preview = computed(() =>
    this.image() ? 'data:image/png;base64,' + this.image() : null,
  );
  protected readonly dirty = computed(
    () =>
      !!this.original() &&
      (this.image() !== this.original()!.pngBase64 ||
        this.published() !== this.original()!.published),
  );

  ngOnInit(): void {
    void this.load();
  }
  protected async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    this.equipmentUnavailable.set(false);
    try {
      const id = this.person().id;
      const request: Observable<OnlineBookingPhotoState> =
        this.kind() === 'equipment' ? this.api.equipmentPhoto(id) : this.api.photo(id);
      const photo = await firstValueFrom(request.pipe(takeUntilDestroyed(this.destroy)));
      if (this.destroy.destroyed) return;
      this.original.set(photo);
      this.image.set(photo.pngBase64);
      this.published.set(photo.published);
    } catch (error) {
      if (!this.destroy.destroyed) {
        this.error.set(errorMessage(error));
        this.equipmentUnavailable.set(
          this.kind() === 'equipment' &&
            error instanceof HttpErrorResponse &&
            (error.status === 403 || error.status === 404),
        );
      }
    } finally {
      if (!this.destroy.destroyed) this.loading.set(false);
    }
  }
  protected async chooseFile(event: Event): Promise<void> {
    const field = event.target as HTMLInputElement;
    const file = field.files?.[0];
    if (!file || this.preparing() || this.saving()) return;
    this.preparing.set(true);
    this.error.set(null);
    this.sizeWarning.set(null);
    try {
      if (this.kind() === 'equipment') await this.checkEquipmentSize(file);
      const png = await preparePublicPhoto(file);
      if (!this.destroy.destroyed) this.image.set(png);
    } catch {
      if (!this.destroy.destroyed) {
        this.sizeWarning.set(null);
        this.error.set(
          'Não foi possível preparar a fotografia. Escolha um JPEG, PNG ou WebP até 10 MiB e 40 megapíxeis.',
        );
      }
    } finally {
      field.value = '';
      if (!this.destroy.destroyed) this.preparing.set(false);
    }
  }
  private async checkEquipmentSize(file: File): Promise<void> {
    try {
      const size = await imageSize(file);
      const ratio = size.width / size.height;
      const aspectOk = [4 / 3, 16 / 9].some((target) => Math.abs(ratio - target) / target <= 0.05);
      if (size.width < 1200 || !aspectOk) {
        this.sizeWarning.set(
          `A imagem escolhida tem ${size.width}×${size.height} px. Para equipamentos, recomenda-se 4:3 ou 16:9 com pelo menos 1200 px de largura.`,
        );
      }
    } catch {
      // Undecodable files are rejected by the preparation step.
    }
  }

  protected remove(): void {
    this.image.set(null);
    this.published.set(false);
    this.sizeWarning.set(null);
  }
  protected close(): void {
    if (this.saving() || this.preparing()) return;
    if (this.dirty()) this.confirmDiscard.set(true);
    else this.closed.emit();
  }
  protected async save(): Promise<void> {
    const original = this.original();
    if (!original || !this.dirty() || this.saving() || this.preparing() || this.stale()) return;
    this.saving.set(true);
    this.error.set(null);
    try {
      const id = this.person().id;
      const body = {
        pngBase64: this.image() === original.pngBase64 ? null : this.image(),
        published: this.published(),
        remove: !this.image(),
        version: original.version,
      };
      const request: Observable<OnlineBookingPhotoState> =
        this.kind() === 'equipment'
          ? this.api.saveEquipmentPhoto(id, body)
          : this.api.savePhoto(id, body);
      const photo = await firstValueFrom(request.pipe(takeUntilDestroyed(this.destroy)));
      if (this.destroy.destroyed) return;
      this.original.set(photo);
      this.image.set(photo.pngBase64);
      this.published.set(photo.published);
      this.saved.emit(photo);
      this.closed.emit();
    } catch (error) {
      if (!this.destroy.destroyed) {
        this.error.set(errorMessage(error));
        if (error instanceof HttpErrorResponse && error.status === 412) this.stale.set(true);
      }
    } finally {
      if (!this.destroy.destroyed) this.saving.set(false);
    }
  }
}
