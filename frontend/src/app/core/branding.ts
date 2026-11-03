import { HttpClient } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterStateSnapshot, TitleStrategy } from '@angular/router';
import { firstValueFrom } from 'rxjs';

export const PRODUCT_NAME = 'GabineteFlow';

/** The name of the installed clinic, set in the Admin panel. Until it is known, the product name stands. */
@Injectable({ providedIn: 'root' })
export class Branding {
  private readonly clinic = signal<string | null>(null);
  readonly custom = computed(() => this.clinic() !== null);
  readonly name = computed(() => this.clinic() ?? PRODUCT_NAME);

  set(name: string | null | undefined): void {
    this.clinic.set(name?.trim() || null);
  }
}

/** Loads the name without holding the application back: if it fails, the product name stays. */
export function loadBranding(): void {
  const branding = inject(Branding);
  const title = inject(Title);
  void firstValueFrom(inject(HttpClient).get<{ name: string | null }>('/api/public/branding'))
    .then((value) => {
      const previous = branding.name();
      branding.set(value.name);
      title.setTitle(title.getTitle().replace(previous, branding.name()));
    })
    .catch(() => undefined);
}

/** Route titles are written with the product name; the browser tab shows the clinic. */
@Injectable()
export class BrandedTitleStrategy extends TitleStrategy {
  private readonly title = inject(Title);
  private readonly branding = inject(Branding);

  override updateTitle(snapshot: RouterStateSnapshot): void {
    const route = this.buildTitle(snapshot);
    this.title.setTitle(
      route ? route.replace(PRODUCT_NAME, this.branding.name()) : this.branding.name(),
    );
  }
}
