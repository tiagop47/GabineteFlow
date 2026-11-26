import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  OnInit,
  computed,
  inject,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { firstValueFrom } from 'rxjs';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { OnlineBookingApi, OnlineBookingCoverPhotoView } from './online-booking-api';
import { imageSize } from './image-size';
import { preparePublicCoverPhoto } from './prepare-public-cover-photo';

@Component({
  selector: 'gf-online-booking-cover-photo',
  imports: [...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block' },
  templateUrl: './online-booking-cover-photo.html',
})
export class OnlineBookingCoverPhoto implements OnInit {
  private readonly api = inject(OnlineBookingApi);
  private readonly destroy = inject(DestroyRef);
  protected readonly original = signal<OnlineBookingCoverPhotoView | null>(null);
  protected readonly image = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly preparing = signal(false);
  protected readonly saving = signal(false);
  protected readonly stale = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly saved = signal(false);
  protected readonly sizeWarning = signal<string | null>(null);
  protected readonly busy = computed(() => this.loading() || this.preparing() || this.saving());
  protected readonly preview = computed(() => {
    const image = this.image();
    return image ? 'data:image/png;base64,' + image : null;
  });
  protected readonly dirty = computed(() => {
    const original = this.original();
    return original !== null && original.pngBase64 !== this.image();
  });

  ngOnInit(): void {
    void this.load();
  }

  protected async load(): Promise<void> {
    if (this.busy()) return;
    this.loading.set(true);
    this.error.set(null);
    try {
      const photo = await firstValueFrom(
        this.api.coverPhoto().pipe(takeUntilDestroyed(this.destroy)),
      );
      if (this.destroy.destroyed) return;
      this.original.set(photo);
      if (!this.stale()) this.image.set(photo.pngBase64);
      this.stale.set(false);
    } catch {
      if (!this.destroy.destroyed)
        this.error.set('Não foi possível carregar a imagem de capa. Tente novamente.');
    } finally {
      if (!this.destroy.destroyed) this.loading.set(false);
    }
  }

  protected async chooseFile(event: Event): Promise<void> {
    const field = event.target as HTMLInputElement;
    const file = field.files?.[0];
    if (!file || this.busy()) return;
    this.preparing.set(true);
    this.error.set(null);
    this.saved.set(false);
    this.sizeWarning.set(null);
    try {
      try {
        const size = await imageSize(file);
        if (size.width < 1600 || size.height < 900) {
          this.sizeWarning.set(
            `A imagem escolhida tem ${size.width}×${size.height} px. Para uma capa nítida, recomenda-se um mínimo de 1600×900 px.`,
          );
        }
      } catch {
        // Undecodable files are rejected by the preparation step below.
      }
      const png = await preparePublicCoverPhoto(file);
      if (!this.destroy.destroyed) this.image.set(png);
    } catch (error) {
      if (!this.destroy.destroyed) {
        this.sizeWarning.set(null);
        this.error.set(
          error instanceof Error ? error.message : 'Não foi possível preparar a imagem de capa.',
        );
      }
    } finally {
      field.value = '';
      if (!this.destroy.destroyed) this.preparing.set(false);
    }
  }

  protected remove(): void {
    this.image.set(null);
    this.error.set(null);
    this.sizeWarning.set(null);
    this.saved.set(false);
  }

  protected async save(): Promise<void> {
    const original = this.original();
    if (!original || !this.dirty() || this.busy() || this.stale()) return;
    this.saving.set(true);
    this.error.set(null);
    this.saved.set(false);
    try {
      const image = this.image();
      const request = image
        ? this.api.saveCoverPhoto(image, original.version)
        : this.api.deleteCoverPhoto(original.version);
      const photo = await firstValueFrom(request.pipe(takeUntilDestroyed(this.destroy)));
      if (this.destroy.destroyed) return;
      this.original.set(photo);
      this.image.set(photo.pngBase64);
      this.saved.set(true);
    } catch (error) {
      if (this.destroy.destroyed) return;
      if (error instanceof HttpErrorResponse && error.status === 412) {
        this.stale.set(true);
      } else if (error instanceof HttpErrorResponse && error.status === 400) {
        this.error.set('O servidor recusou a imagem de capa. Escolha outra imagem.');
      } else {
        this.error.set('Não foi possível guardar a imagem de capa. Tente novamente.');
      }
    } finally {
      if (!this.destroy.destroyed) this.saving.set(false);
    }
  }
}
