import { HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { computed, DestroyRef, inject, signal } from '@angular/core';
import {
  AbstractControl,
  FormBuilder,
  ValidationErrors,
  Validators,
  ValueChangeEvent,
} from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { injectClinicOperation } from '../../core/clinic-operation';
import { errorMessage } from '../../core/errors';
import { OnlineBookingApi, PublicProfile, SavePublicProfile } from './online-booking-api';
import {
  NEWER_EDITS_NOTICE,
  PagePublishedMode,
  PublicProfileForm,
} from './online-booking-settings-types';

function sameStringArray(a: readonly string[], b: readonly string[]): boolean {
  if (a.length !== b.length) return false;
  for (let i = 0; i < a.length; i++) {
    if (a[i] !== b[i]) return false;
  }
  return true;
}

function phonePattern(control: AbstractControl): ValidationErrors | null {
  const value = typeof control.value === 'string' ? control.value : '';
  if (/^\s*$/.test(value)) return null;
  return /^[0-9+\s()-]+$/.test(value) && /\d/.test(value) ? null : { pattern: true };
}

export interface OnlineBookingProfileEditorHooks {
  /** True when saving would publish a page with missing essentials (shared confirm dialog). */
  needsPublishConfirm(): boolean;
  /** Opens the shared publish-confirmation dialog for the profile editor. */
  requestPublishConfirm(): void;
  /** Clears quick-link copy feedback after a successful profile load/save. */
  resetCopyFeedback(): void;
}

/**
 * Public profile tab state: draft form, highlights and load/save with
 * stale-version handling. Created by the settings page inside its injection
 * context so effects, HTTP and destroy hooks keep the page's lifetime.
 */
export class OnlineBookingProfileEditor {
  private readonly api = inject(OnlineBookingApi);
  private readonly fb = inject(FormBuilder);
  private readonly destroyRef = inject(DestroyRef);
  private readonly loadOp = injectClinicOperation();
  private readonly saveOp = injectClinicOperation();

  readonly form: PublicProfileForm = this.fb.nonNullable.group({
    tagline: ['', [Validators.maxLength(120)]],
    about: ['', [Validators.maxLength(2000)]],
    addressLine: ['', [Validators.maxLength(200)]],
    postalCode: ['', [Validators.maxLength(20)]],
    city: ['', [Validators.maxLength(100)]],
    phone: ['', [Validators.maxLength(30), phonePattern]],
    email: ['', [Validators.email, Validators.maxLength(200)]],
    openingHours: ['', [Validators.maxLength(500)]],
    showServices: [true],
    showTeam: [true],
    showEquipment: [false],
    showContacts: [true],
    showPrices: [false],
    pagePublishedMode: ['auto' as PagePublishedMode],
  });
  readonly savedPagePublished = signal<boolean | null>(null);
  readonly highlights = signal<string[]>([]);
  readonly newHighlight = signal('');
  readonly highlightError = signal<string | null>(null);
  readonly profileLoading = signal(true);
  readonly profileLoaded = signal(false);
  readonly profileSaving = signal(false);
  readonly profileError = signal<string | null>(null);
  readonly profileNotice = signal<string | null>(null);
  readonly profileStale = signal(false);
  readonly coverPresent = signal<boolean | null>(null);
  /** Bumps on every draft edit so host computeds (page quality) stay reactive. */
  readonly formTick = signal(0);

  private readonly savedHighlights = signal<string[]>([]);
  profileVersion = 0;
  private draftRev = 0;

  readonly invalid = computed(() => {
    this.formTick();
    return this.form.invalid;
  });
  readonly dirty = computed(() => {
    this.formTick();
    return (
      this.form.dirty ||
      !sameStringArray(this.highlights(), this.savedHighlights()) ||
      this.newHighlight().trim().length > 0
    );
  });
  readonly saveDisabled = computed(() => this.invalid() || this.profileSaving());

  constructor(private readonly hooks: OnlineBookingProfileEditorHooks) {
    this.form.events.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((event) => {
      if (event instanceof ValueChangeEvent) this.draftRev++;
      this.formTick.update((n) => n + 1);
    });
  }

  async load(): Promise<void> {
    if (!this.api.profile) {
      this.profileLoading.set(false);
      return;
    }
    this.saveOp.invalidate();
    this.profileSaving.set(false);
    const op = this.loadOp.begin();
    this.profileLoading.set(true);
    this.profileError.set(null);
    this.profileStale.set(false);
    try {
      const profile = await firstValueFrom(this.api.profile());
      if (!op.current()) return;
      this.updateSavedProfile(profile);
      this.resetProfileDraft(profile);
    } catch (error) {
      if (!op.current()) return;
      this.profileLoaded.set(false);
      this.profileError.set(errorMessage(error));
    } finally {
      if (op.ownsBusy()) this.profileLoading.set(false);
    }
  }

  private updateSavedProfile(profile: PublicProfile): void {
    this.profileVersion = profile.version;
    this.savedPagePublished.set(profile.pagePublished ?? null);
    this.savedHighlights.set([...(profile.highlights ?? [])]);
    this.coverPresent.set(profile.hasCoverPhoto === true);
    this.profileLoaded.set(true);
    this.hooks.resetCopyFeedback();
  }

  private resetProfileDraft(profile: PublicProfile): void {
    const published = profile.pagePublished;
    const pagePublishedMode: PagePublishedMode =
      published === true ? 'published' : published === false ? 'hidden' : 'auto';
    this.form.reset({
      tagline: profile.tagline ?? '',
      about: profile.about ?? '',
      addressLine: profile.addressLine ?? '',
      postalCode: profile.postalCode ?? '',
      city: profile.city ?? '',
      phone: profile.phone ?? '',
      email: profile.email ?? '',
      openingHours: profile.openingHours ?? '',
      showServices: profile.showServices,
      showTeam: profile.showTeam,
      showEquipment: profile.showEquipment,
      showContacts: profile.showContacts,
      showPrices: profile.showPrices === true,
      pagePublishedMode,
    });
    this.highlights.set([...this.savedHighlights()]);
    this.newHighlight.set('');
    this.highlightError.set(null);
  }

  onHighlightInput(value: string): void {
    this.draftRev++;
    this.newHighlight.set(value);
    this.highlightError.set(null);
  }

  addHighlight(): void {
    const text = this.newHighlight().trim();
    if (!text) return;
    if (text.length > 80) {
      this.highlightError.set('Cada destaque pode ter no máximo 80 caracteres.');
      return;
    }
    if (this.highlights().length >= 6) {
      this.highlightError.set('Já atingiu o limite de 6 destaques.');
      return;
    }
    this.draftRev++;
    this.highlights.update((current) => [...current, text]);
    this.newHighlight.set('');
    this.highlightError.set(null);
  }

  removeHighlight(index: number): void {
    this.draftRev++;
    this.highlights.update((current) => current.filter((_, i) => i !== index));
    this.highlightError.set(null);
  }

  save(): void {
    this.form.markAllAsTouched();
    if (this.form.invalid || this.profileSaving()) return;
    if (this.hooks.needsPublishConfirm()) {
      this.hooks.requestPublishConfirm();
      return;
    }
    void this.performSave();
  }

  async performSave(): Promise<void> {
    if (!this.absorbDraftHighlight()) return;
    const op = this.saveOp.begin();
    this.profileSaving.set(true);
    this.profileError.set(null);
    this.profileNotice.set(null);
    this.profileStale.set(false);
    const draftRev = this.draftRev;
    const payload = this.buildPublicProfilePayload();
    try {
      const saved = await firstValueFrom(this.api.saveProfile(payload));
      if (!op.current()) return;
      this.updateSavedProfile(saved);
      if (this.draftRev !== draftRev) {
        this.form.markAsDirty();
        this.profileNotice.set(NEWER_EDITS_NOTICE);
        return;
      }
      this.resetProfileDraft(saved);
      this.profileNotice.set('Página pública guardada.');
    } catch (error) {
      if (!op.current()) return;
      if (error instanceof HttpErrorResponse && error.status === 412) {
        this.profileStale.set(true);
      }
      this.profileError.set(errorMessage(error));
    } finally {
      if (op.ownsBusy()) this.profileSaving.set(false);
    }
  }

  private absorbDraftHighlight(): boolean {
    const draft = this.newHighlight().trim();
    if (!draft) return true;
    if (draft.length > 80) {
      this.highlightError.set('O destaque por adicionar excede 80 caracteres.');
      return false;
    }
    if (this.highlights().length >= 6) {
      this.highlightError.set(
        'Já atingiu o limite de 6 destaques. Remova um destaque ou limpe o texto por adicionar antes de guardar.',
      );
      return false;
    }
    this.highlights.update((current) => [...current, draft]);
    this.newHighlight.set('');
    this.highlightError.set(null);
    return true;
  }

  private buildPublicProfilePayload(): SavePublicProfile {
    const v = this.form.getRawValue();
    const trimOrNull = (value: string) => value.trim() || null;
    const payload: SavePublicProfile = {
      tagline: trimOrNull(v.tagline),
      about: trimOrNull(v.about),
      addressLine: trimOrNull(v.addressLine),
      postalCode: trimOrNull(v.postalCode),
      city: trimOrNull(v.city),
      phone: trimOrNull(v.phone),
      email: trimOrNull(v.email),
      openingHours: trimOrNull(v.openingHours),
      highlights: this.highlights(),
      showServices: v.showServices,
      showTeam: v.showTeam,
      showEquipment: v.showEquipment,
      showContacts: v.showContacts,
      showPrices: v.showPrices,
      version: this.profileVersion,
    };
    if (v.pagePublishedMode === 'published') payload.pagePublished = true;
    else if (v.pagePublishedMode === 'hidden') payload.pagePublished = false;
    return payload;
  }
}
