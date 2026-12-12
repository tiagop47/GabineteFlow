import { HttpErrorResponse } from '@angular/common/http';
import { computed, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { AbstractControl, FormControl, ValidationErrors, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import type {
  PortalPreIntakeView,
  PortalRequestItem,
  SavePortalPreIntakeRequest,
} from './online-booking-api';
import type { PortalContext } from './patient-portal-context';
import { appointmentRange } from './patient-portal-helpers';
import type { PortalRequestsState } from './patient-portal-requests';

const nonBlankText = (control: AbstractControl): ValidationErrors | null =>
  (control.value ?? '').trim().length === 0 ? { blank: true } : null;

export interface PortalPreIntakeHooks {
  heading(): HTMLElement | undefined;
  form(): HTMLFormElement | undefined;
}

/** Optional clinical pre-intake for an accepted appointment, with consent and revocation. */
export class PortalPreIntakeState {
  readonly preIntakeFor = signal<string | null>(null);
  readonly preIntakeLoading = signal(false);
  readonly preIntake = signal<PortalPreIntakeView | null>(null);
  readonly preIntakeError = signal('');
  readonly preIntakeBusy = signal(false);
  readonly preIntakeStale = signal(false);
  readonly preIntakeLoadFailed = signal(false);
  readonly preIntakeNotice = signal('');
  readonly preIntakeConfirmRevoke = signal(false);
  readonly confirmDiscard = signal(false);
  readonly expiredDraft = signal(false);
  private expiringWithDraft = false;
  private afterDiscard?: () => void;
  readonly preIntakeMainReason = new FormControl('', {
    nonNullable: true,
    validators: [Validators.required, nonBlankText, Validators.maxLength(1000)],
  });
  readonly preIntakeAllergies = new FormControl('', {
    nonNullable: true,
    validators: [Validators.maxLength(1000)],
  });
  readonly preIntakeMedication = new FormControl('', {
    nonNullable: true,
    validators: [Validators.maxLength(1000)],
  });
  readonly preIntakeNotes = new FormControl('', {
    nonNullable: true,
    validators: [Validators.maxLength(1500)],
  });
  readonly preIntakeConsent = new FormControl(false, {
    nonNullable: true,
    validators: [Validators.requiredTrue],
  });

  readonly preIntakeFormVisible = computed(() => {
    if (!this.preIntakeFor() || this.preIntakeLoading() || this.preIntakeLoadFailed()) return false;
    const view = this.preIntake();
    return !view || (view.canEdit && view.status === 'Submitted');
  });
  readonly preIntakeReadOnly = computed(() => {
    const view = this.preIntake();
    return view && !view.canEdit && view.status === 'Submitted' ? view : null;
  });
  readonly preIntakeTargetLabel = computed(() => {
    const id = this.preIntakeFor();
    const result = this.requests.currentPageRequests();
    const item = id && result ? result.items.find((entry) => entry.id === id) : undefined;
    return item && result ? `${item.serviceName} · ${appointmentRange(item, result.timeZone)}` : '';
  });

  constructor(
    private readonly ctx: PortalContext,
    private readonly requests: PortalRequestsState,
    private readonly hooks: PortalPreIntakeHooks,
  ) {
    ctx.onClear(() => {
      if (!this.expiringWithDraft) this.closePreIntake();
    });
  }

  async openPreIntake(item: PortalRequestItem): Promise<void> {
    const ctx = this.ctx;
    if (ctx.busy() || this.preIntakeBusy() || this.preIntakeFor() === item.id) return;
    if (this.hasUnsavedChanges()) {
      this.requestClose(() => void this.openPreIntake(item));
      return;
    }
    const slug = ctx.slug();
    const generation = ctx.generation;
    this.preIntakeFor.set(item.id);
    this.preIntake.set(null);
    this.preIntakeError.set('');
    this.preIntakeStale.set(false);
    this.preIntakeLoadFailed.set(false);
    this.preIntakeNotice.set('');
    this.preIntakeConfirmRevoke.set(false);
    this.preIntakeLoading.set(true);
    this.resetPreIntakeForm();
    try {
      const view = await firstValueFrom(
        ctx.api.portalPreIntake(slug, item.id).pipe(takeUntilDestroyed(ctx.destroy)),
      );
      if (!ctx.isCurrentSession(generation, slug) || this.preIntakeFor() !== item.id) return;
      this.preIntake.set(view);
      if (view && view.status === 'Submitted') this.fillForm(view);
    } catch (error) {
      if (!ctx.isCurrentSession(generation, slug)) return;
      if (error instanceof HttpErrorResponse && error.status === 401) {
        this.expirePreIntakeSession();
      } else {
        this.preIntakeError.set('Não foi possível carregar a pré-ficha. Tente novamente.');
        this.preIntakeLoadFailed.set(true);
      }
    } finally {
      if (ctx.isCurrentSession(generation, slug) && this.preIntakeFor() === item.id) {
        this.preIntakeLoading.set(false);
        this.focusPreIntakeHeading();
      }
    }
  }

  requestClose(afterClose?: () => void): void {
    if (this.preIntakeBusy()) return;
    if (this.hasUnsavedChanges()) {
      this.afterDiscard = afterClose;
      this.confirmDiscard.set(true);
      return;
    }
    this.closePreIntake();
    afterClose?.();
  }

  cancelDiscard(): void {
    this.afterDiscard = undefined;
    this.confirmDiscard.set(false);
  }

  discardAndClose(): void {
    const next = this.afterDiscard;
    this.closePreIntake();
    next?.();
  }

  hasUnsavedChanges(): boolean {
    return [
      this.preIntakeMainReason,
      this.preIntakeAllergies,
      this.preIntakeMedication,
      this.preIntakeNotes,
      this.preIntakeConsent,
    ].some((control) => control.dirty);
  }

  private expirePreIntakeSession(): void {
    this.expiringWithDraft = this.hasUnsavedChanges();
    try {
      this.ctx.expireSession();
    } finally {
      this.expiringWithDraft = false;
    }
    if (!this.preIntakeFor()) return;
    this.preIntake.set(null);
    this.preIntakeError.set('');
    this.preIntakeStale.set(false);
    this.preIntakeLoading.set(false);
    this.preIntakeBusy.set(false);
    this.preIntakeLoadFailed.set(false);
    this.preIntakeConfirmRevoke.set(false);
    this.expiredDraft.set(true);
    this.focusPreIntakeHeading();
  }

  closePreIntake(): void {
    this.expiredDraft.set(false);
    this.cancelDiscard();
    this.preIntakeFor.set(null);
    this.preIntake.set(null);
    this.preIntakeError.set('');
    this.preIntakeStale.set(false);
    this.preIntakeLoading.set(false);
    this.preIntakeBusy.set(false);
    this.preIntakeLoadFailed.set(false);
    this.preIntakeNotice.set('');
    this.preIntakeConfirmRevoke.set(false);
    this.resetPreIntakeForm();
  }

  async savePreIntake(): Promise<void> {
    const ctx = this.ctx;
    const token = ctx.session();
    const appointmentId = this.preIntakeFor();
    if (!token || !appointmentId || this.preIntakeBusy()) return;
    if (!this.validatePreIntakeFields()) return;
    const slug = ctx.slug();
    const generation = ctx.generation;
    this.preIntakeBusy.set(true);
    this.preIntakeError.set('');
    this.preIntakeStale.set(false);
    this.preIntakeNotice.set('');
    const body = this.buildPreIntakePayload();
    try {
      const view = await firstValueFrom(
        ctx.api
          .savePortalPreIntake(slug, appointmentId, body, token)
          .pipe(takeUntilDestroyed(ctx.destroy)),
      );
      if (!ctx.isCurrentSession(generation, slug) || this.preIntakeFor() !== appointmentId) return;
      this.preIntake.set(view);
      this.preIntakeNotice.set('Pré-ficha guardada.');
      this.requests.updatePreIntakeStatus(appointmentId, 'Submitted');
      this.fillForm(view);
    } catch (error) {
      if (!ctx.isCurrentSession(generation, slug)) return;
      this.handleMutationError(
        error,
        'Não foi possível guardar: a pré-ficha já não pode ser alterada ou a marcação não está disponível.',
        'Não foi possível guardar a pré-ficha. Tente novamente.',
      );
    } finally {
      if (ctx.isCurrentSession(generation, slug) && this.preIntakeFor() === appointmentId) {
        this.preIntakeBusy.set(false);
      }
    }
  }

  private validatePreIntakeFields(): boolean {
    const controls = [
      { control: this.preIntakeMainReason, label: 'motivo principal' },
      { control: this.preIntakeAllergies, label: 'alergias ou contraindicações' },
      { control: this.preIntakeMedication, label: 'medicação atual ou condições' },
      { control: this.preIntakeNotes, label: 'observações' },
      { control: this.preIntakeConsent, label: 'consentimento' },
    ];
    for (const item of controls) item.control.markAsTouched();
    const invalidFields = controls.filter((item) => item.control.invalid).map((item) => item.label);
    if (!invalidFields.length) return true;
    const quoted = invalidFields.map((field) => `«${field}»`);
    const list =
      quoted.length === 1
        ? quoted[0]
        : `${quoted.slice(0, -1).join(', ')} e ${quoted[quoted.length - 1]}`;
    this.preIntakeError.set(
      invalidFields.length === 1
        ? `Verifique o campo ${list} antes de guardar.`
        : `Verifique os campos ${list} antes de guardar.`,
    );
    // Move focus to the first invalid control so the error is not silent.
    setTimeout(() => {
      const form = this.hooks.form();
      if (!form) return;
      const invalid = form.querySelector<HTMLElement>('[aria-invalid="true"]');
      (invalid ?? form.querySelector<HTMLElement>('#pre-intake-consent'))?.focus();
    });
    return false;
  }

  private buildPreIntakePayload(): SavePortalPreIntakeRequest {
    return {
      mainReason: this.preIntakeMainReason.value.trim(),
      allergiesOrContraindications: this.preIntakeAllergies.value.trim() || null,
      currentMedicationOrConditions: this.preIntakeMedication.value.trim() || null,
      additionalNotes: this.preIntakeNotes.value.trim() || null,
      consentAccepted: true,
      version: this.preIntake()?.version ?? 0,
    };
  }

  confirmRevokePreIntake(): void {
    this.preIntakeConfirmRevoke.set(false);
    void this.revokePreIntake();
  }

  cancelRevokePreIntake(): void {
    this.preIntakeConfirmRevoke.set(false);
  }

  async revokePreIntake(): Promise<void> {
    const ctx = this.ctx;
    const token = ctx.session();
    const appointmentId = this.preIntakeFor();
    if (!token || !appointmentId || this.preIntakeBusy()) return;
    const slug = ctx.slug();
    const generation = ctx.generation;
    const version = this.preIntake()?.version ?? 0;
    this.preIntakeBusy.set(true);
    this.preIntakeError.set('');
    this.preIntakeStale.set(false);
    this.preIntakeNotice.set('');
    try {
      const view = await firstValueFrom(
        ctx.api
          .revokePortalPreIntake(slug, appointmentId, version, token)
          .pipe(takeUntilDestroyed(ctx.destroy)),
      );
      if (!ctx.isCurrentSession(generation, slug) || this.preIntakeFor() !== appointmentId) return;
      this.preIntake.set(view);
      this.preIntakeNotice.set('Consentimento retirado e pré-ficha limpa.');
      this.requests.updatePreIntakeStatus(appointmentId, 'Revoked');
      this.resetPreIntakeForm();
    } catch (error) {
      if (!ctx.isCurrentSession(generation, slug)) return;
      this.handleMutationError(
        error,
        'Não foi possível retirar o consentimento: a pré-ficha já não está disponível. Atualize os pedidos.',
        'Não foi possível retirar o consentimento. Tente novamente.',
      );
    } finally {
      if (ctx.isCurrentSession(generation, slug) && this.preIntakeFor() === appointmentId) {
        this.preIntakeBusy.set(false);
      }
    }
  }

  async reloadPreIntake(): Promise<void> {
    const ctx = this.ctx;
    const slug = ctx.slug();
    const appointmentId = this.preIntakeFor();
    if (!appointmentId) return;
    const generation = ctx.generation;
    this.preIntakeLoading.set(true);
    this.preIntakeError.set('');
    this.preIntakeStale.set(false);
    this.preIntakeLoadFailed.set(false);
    try {
      const view = await firstValueFrom(
        ctx.api.portalPreIntake(slug, appointmentId).pipe(takeUntilDestroyed(ctx.destroy)),
      );
      if (!ctx.isCurrentSession(generation, slug) || this.preIntakeFor() !== appointmentId) return;
      this.preIntake.set(view);
      if (view && view.status === 'Submitted') this.fillForm(view);
      else this.resetPreIntakeForm();
    } catch (error) {
      if (!ctx.isCurrentSession(generation, slug)) return;
      if (error instanceof HttpErrorResponse && error.status === 401) {
        this.expirePreIntakeSession();
      } else {
        this.preIntakeError.set('Não foi possível carregar a pré-ficha. Tente novamente.');
        this.preIntakeLoadFailed.set(true);
      }
    } finally {
      if (ctx.isCurrentSession(generation, slug) && this.preIntakeFor() === appointmentId) {
        this.preIntakeLoading.set(false);
      }
    }
  }

  private handleMutationError(error: unknown, conflictMessage: string, fallback: string): void {
    if (!(error instanceof HttpErrorResponse)) {
      this.preIntakeError.set(fallback);
    } else if (error.status === 401) {
      this.expirePreIntakeSession();
    } else if (error.status === 409) {
      this.preIntakeError.set(conflictMessage);
    } else if (error.status === 412) {
      this.preIntakeError.set('A pré-ficha foi alterada noutro local. Recarregue para continuar.');
      this.preIntakeStale.set(true);
    } else if (error.status === 429) {
      this.preIntakeError.set('Fez vários pedidos. Aguarde um minuto e volte a tentar.');
    } else {
      this.preIntakeError.set(fallback);
    }
  }

  private fillForm(view: PortalPreIntakeView): void {
    this.preIntakeMainReason.setValue(view.mainReason ?? '');
    this.preIntakeAllergies.setValue(view.allergiesOrContraindications ?? '');
    this.preIntakeMedication.setValue(view.currentMedicationOrConditions ?? '');
    this.preIntakeNotes.setValue(view.additionalNotes ?? '');
    this.preIntakeConsent.setValue(true);
    this.markFormPristine();
  }

  private focusPreIntakeHeading(): void {
    setTimeout(() => {
      const heading = this.hooks.heading();
      if (!heading) return;
      heading.focus({ preventScroll: true });
      heading.scrollIntoView?.({ block: 'start' });
    });
  }

  private resetPreIntakeForm(): void {
    this.preIntakeMainReason.setValue('');
    this.preIntakeAllergies.setValue('');
    this.preIntakeMedication.setValue('');
    this.preIntakeNotes.setValue('');
    this.preIntakeConsent.setValue(false);
    this.markFormPristine();
  }

  private markFormPristine(): void {
    this.preIntakeMainReason.markAsPristine();
    this.preIntakeAllergies.markAsPristine();
    this.preIntakeMedication.markAsPristine();
    this.preIntakeNotes.markAsPristine();
    this.preIntakeConsent.markAsPristine();
  }
}
