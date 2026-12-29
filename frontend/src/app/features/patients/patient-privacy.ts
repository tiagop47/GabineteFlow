import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  effect,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { FormsModule } from '@angular/forms';
import { DomSanitizer, SafeUrl } from '@angular/platform-browser';
import { Subscription } from 'rxjs';
import { Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import { Patient } from '../../core/models';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { PatientPrivacyApi } from './patient-privacy.api';
import {
  CommunicationPreferences,
  mergeCommunicationPreferences,
  PreferenceField,
  PreferenceKey,
} from './patient-privacy-conflict';

/** GDPR rights of the patient (Admin): export everything held, or anonymize the identity.
 * Clinical and financial records stay, as the law requires, without an identifiable owner. */
@Component({
  selector: 'gf-patient-privacy',
  imports: [...UI_PRIMITIVES, FormsModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './patient-privacy.html',
})
export class PatientPrivacy {
  private readonly api = inject(PatientPrivacyApi);
  private readonly sanitizer = inject(DomSanitizer);
  private readonly session = inject(Session, { optional: true });
  private readonly destroyRef = inject(DestroyRef);

  readonly patient = input.required<Patient>();
  readonly changed = output<void>();
  readonly anonymized = output<string>();

  protected readonly busy = signal(false);
  protected readonly busyKey = signal<'' | 'load' | 'save' | 'export' | 'anonymize'>('');

  protected readonly preferences = signal<CommunicationPreferences | null>(null);
  protected readonly serverPreferences = signal<CommunicationPreferences | null>(null);
  protected readonly preferenceConflicts = signal<PreferenceField[]>([]);
  private preferencesBaseline: CommunicationPreferences | null = null;
  private editedPreferences = new Set<PreferenceKey>();
  protected readonly preferencesSaved = signal(false);
  protected readonly prefsLoadError = signal<string | null>(null);
  protected readonly prefsLoadForbidden = signal(false);
  protected readonly prefsSaveError = signal<string | null>(null);
  protected readonly prefsSaveConflict = signal(false);
  protected readonly prefsSaveForbidden = signal(false);
  protected readonly prefsConflictReloadFailed = signal(false);

  protected readonly confirmingExport = signal(false);
  protected readonly exportStarted = signal(false);
  protected readonly exportDownloadUrl = signal<SafeUrl | null>(null);
  protected readonly exportDownloadName = signal('');
  protected readonly exportError = signal<string | null>(null);
  protected readonly exportForbidden = signal(false);

  protected readonly confirming = signal(false);
  protected readonly anonymizeError = signal<string | null>(null);

  private destroyed = false;
  private sawAuthenticatedSession = false;
  private contextGeneration = 0;
  private lastPatientId: string | null = null;
  private rawExportUrl: string | null = null;
  private prefsSub: Subscription | null = null;
  private exportSub: Subscription | null = null;
  private anonymizeSub: Subscription | null = null;

  constructor() {
    this.destroyRef.onDestroy(() => {
      this.destroyed = true;
      this.cancelInFlightRequests();
      this.revokeExportUrl();
    });

    effect(() => {
      const patientId = this.patient().id;
      const user = this.session?.user() ?? null;
      if (user) this.sawAuthenticatedSession = true;
      const authorized = this.isAuthorized();
      const changedPatient = this.lastPatientId !== null && this.lastPatientId !== patientId;
      this.lastPatientId = patientId;
      if (changedPatient || !authorized) {
        this.resetContext();
      }
    });
  }

  protected requestExport(): void {
    this.confirmingExport.set(true);
    this.exportError.set(null);
    this.exportForbidden.set(false);
    this.exportStarted.set(false);
    this.revokeExportUrl();
  }

  protected cancelExport(): void {
    this.exportSub?.unsubscribe();
    this.exportSub = null;
    if (this.busyKey() === 'export') {
      this.busy.set(false);
      this.busyKey.set('');
    }
    this.confirmingExport.set(false);
    this.exportError.set(null);
    this.exportForbidden.set(false);
  }

  protected toggleAnonymize(): void {
    if (this.confirming()) {
      this.cancelAnonymize();
      return;
    }
    this.anonymizeError.set(null);
    this.confirming.set(true);
  }

  protected cancelAnonymize(): void {
    this.confirming.set(false);
    this.anonymizeError.set(null);
  }

  protected applyServerPreferences(): void {
    const latest = this.serverPreferences();
    if (!latest) return;
    this.resetPreferenceDraft(latest);
    this.serverPreferences.set(null);
    this.prefsSaveConflict.set(false);
    this.prefsSaveError.set(null);
    this.prefsConflictReloadFailed.set(false);
  }

  protected hasPreferenceConflict(key: PreferenceKey): boolean {
    return this.preferenceConflicts().some((field) => field.key === key);
  }

  hasUnsavedChanges(): boolean {
    return this.editedPreferences.size > 0;
  }

  protected editPreference(key: PreferenceKey, value: boolean): void {
    const draft = this.preferences();
    if (!draft || this.busy() || this.hasPreferenceConflict(key)) return;
    this.editedPreferences.add(key);
    this.preferences.set({ ...draft, [key]: value });
  }

  protected resolvePreference(key: PreferenceKey, keepLocal: boolean): void {
    const draft = this.preferences();
    const latest = this.serverPreferences();
    if (!draft || !latest || this.busy() || !this.hasPreferenceConflict(key)) return;
    if (!keepLocal) {
      this.preferences.set({ ...draft, [key]: latest[key] });
      this.editedPreferences.delete(key);
    }
    this.preferenceConflicts.update((fields) => fields.filter((field) => field.key !== key));
  }

  private resetPreferenceDraft(latest: CommunicationPreferences | null): void {
    this.preferencesBaseline = latest;
    this.preferences.set(latest);
    this.editedPreferences.clear();
    this.preferenceConflicts.set([]);
  }

  private mergePreferenceDraft(latest: CommunicationPreferences): void {
    const draft = this.preferences();
    const baseline = this.preferencesBaseline;
    if (!draft || !baseline) return;

    const result = mergeCommunicationPreferences(
      baseline,
      draft,
      latest,
      this.editedPreferences,
    );
    this.preferencesBaseline = latest;
    this.editedPreferences = result.edited;
    this.preferences.set(result.merged);
    this.preferenceConflicts.set(result.conflicts);
  }

  protected reloadConflictPreferences(): void {
    if (this.busy()) return;
    this.fetchConflictServerPreferences(this.patient().id, this.contextGeneration);
  }

  protected loadPreferences(): Promise<void> {
    if (this.busy() || this.prefsLoadForbidden()) return Promise.resolve();
    const patientId = this.patient().id;
    const generation = this.contextGeneration;
    this.busy.set(true);
    this.busyKey.set('load');
    this.prefsLoadError.set(null);
    this.preferencesSaved.set(false);
    this.prefsSub?.unsubscribe();

    return new Promise<void>((resolve) => {
      this.prefsSub = this.api
        .communicationPreferences(patientId)
        .subscribe({
          next: (preferences) => {
            this.finishBusy('load');
            if (this.isStaleContext(generation, patientId)) {
              resolve();
              return;
            }
            this.resetPreferenceDraft(preferences);
            this.serverPreferences.set(null);
            this.prefsLoadError.set(null);
            this.prefsLoadForbidden.set(false);
            this.prefsSaveError.set(null);
            this.prefsSaveConflict.set(false);
            this.prefsSaveForbidden.set(false);
            this.prefsConflictReloadFailed.set(false);
            resolve();
          },
          error: (error) => {
            this.finishBusy('load');
            if (this.isStaleContext(generation, patientId)) {
              resolve();
              return;
            }
            this.prefsLoadForbidden.set(error instanceof HttpErrorResponse && error.status === 403);
            this.prefsLoadError.set(errorMessage(error));
            resolve();
          },
        });
    });
  }

  protected savePreferences(): Promise<void> {
    const preferences = this.preferences();
    if (
      !preferences ||
      !this.patient().active ||
      this.busy() ||
      this.prefsSaveForbidden() ||
      (this.prefsSaveConflict() && !this.serverPreferences()) ||
      this.preferenceConflicts().length > 0
    ) {
      return Promise.resolve();
    }
    const patientId = this.patient().id;
    const generation = this.contextGeneration;
    this.busy.set(true);
    this.busyKey.set('save');
    this.preferencesSaved.set(false);
    this.prefsSaveError.set(null);
    this.prefsSub?.unsubscribe();

    return new Promise<void>((resolve) => {
      this.prefsSub = this.api
        .saveCommunicationPreferences(patientId, preferences)
        .subscribe({
          next: (saved) => {
            this.finishBusy('save');
            if (this.isStaleContext(generation, patientId)) {
              resolve();
              return;
            }
            this.resetPreferenceDraft(saved);
            this.serverPreferences.set(null);
            this.prefsSaveConflict.set(false);
            this.prefsSaveError.set(null);
            this.prefsConflictReloadFailed.set(false);
            this.preferencesSaved.set(true);
            this.changed.emit();
            resolve();
          },
          error: (error) => {
            this.finishBusy('save');
            if (this.isStaleContext(generation, patientId)) {
              resolve();
              return;
            }
            const status = error instanceof HttpErrorResponse ? error.status : null;
            if (status === 403) {
              this.prefsSaveForbidden.set(true);
              this.prefsSaveConflict.set(false);
              this.serverPreferences.set(null);
              this.prefsSaveError.set(errorMessage(error));
              resolve();
              return;
            }
            if (status === 412) {
              this.prefsSaveConflict.set(true);
              this.serverPreferences.set(null);
              this.prefsConflictReloadFailed.set(false);
              this.prefsSaveError.set(errorMessage(error));
              this.fetchConflictServerPreferences(patientId, generation).then(resolve);
              return;
            }
            this.prefsSaveConflict.set(false);
            this.serverPreferences.set(null);
            this.prefsSaveError.set(errorMessage(error));
            resolve();
          },
        });
    });
  }

  protected export(): Promise<void> {
    if (this.busy() || !this.confirmingExport() || this.exportForbidden()) {
      return Promise.resolve();
    }
    const patientId = this.patient().id;
    const generation = this.contextGeneration;
    this.busy.set(true);
    this.busyKey.set('export');
    this.exportError.set(null);
    this.exportForbidden.set(false);
    this.exportStarted.set(false);
    this.revokeExportUrl();
    this.exportSub?.unsubscribe();

    return new Promise<void>((resolve) => {
      this.exportSub = this.api.exportPatientData(patientId).subscribe({
        next: (blob) => {
          this.finishBusy('export');
          if (this.isStaleContext(generation, patientId) || !this.confirmingExport()) {
            resolve();
            return;
          }
          const url = URL.createObjectURL(blob);
          const filename = `cliente-${patientId}.json`;
          this.rawExportUrl = url;
          this.exportDownloadUrl.set(this.sanitizer.bypassSecurityTrustUrl(url));
          this.exportDownloadName.set(filename);
          const link = Object.assign(document.createElement('a'), {
            href: url,
            download: filename,
          });
          link.click();
          this.confirmingExport.set(false);
          this.exportStarted.set(true);
          resolve();
        },
        error: (error) => {
          this.finishBusy('export');
          if (this.isStaleContext(generation, patientId) || !this.confirmingExport()) {
            resolve();
            return;
          }
          this.exportForbidden.set(error instanceof HttpErrorResponse && error.status === 403);
          this.exportError.set(errorMessage(error));
          resolve();
        },
      });
    });
  }

  protected anonymize(confirmName: string): Promise<void> {
    if (this.busy() || !this.confirming()) return Promise.resolve();
    const patient = this.patient();
    const generation = this.contextGeneration;
    this.busy.set(true);
    this.busyKey.set('anonymize');
    this.anonymizeError.set(null);
    this.anonymizeSub?.unsubscribe();

    return new Promise<void>((resolve) => {
      this.anonymizeSub = this.api
        .anonymizePatient(patient.id, {
          confirmName,
          version: patient.version ?? 1,
        })
        .subscribe({
          next: () => {
            this.finishBusy('anonymize');
            if (this.isStaleContext(generation, patient.id)) {
              resolve();
              return;
            }
            this.confirming.set(false);
            this.anonymizeError.set(null);
            this.resetPreferenceDraft(null);
            this.serverPreferences.set(null);
            this.preferencesSaved.set(false);
            this.anonymized.emit(patient.id);
            resolve();
          },
          error: (error) => {
            this.finishBusy('anonymize');
            if (this.isStaleContext(generation, patient.id) || !this.confirming()) {
              resolve();
              return;
            }
            this.anonymizeError.set(errorMessage(error));
            resolve();
          },
        });
    });
  }

  private fetchConflictServerPreferences(patientId: string, generation: number): Promise<void> {
    this.busy.set(true);
    this.busyKey.set('load');
    this.prefsConflictReloadFailed.set(false);
    this.prefsSub?.unsubscribe();

    return new Promise<void>((resolve) => {
      this.prefsSub = this.api
        .communicationPreferences(patientId)
        .subscribe({
          next: (latest) => {
            this.finishBusy('load');
            if (this.isStaleContext(generation, patientId)) {
              resolve();
              return;
            }
            this.mergePreferenceDraft(latest);
            this.serverPreferences.set(latest);
            this.prefsConflictReloadFailed.set(false);
            resolve();
          },
          error: (error) => {
            this.finishBusy('load');
            if (this.isStaleContext(generation, patientId)) {
              resolve();
              return;
            }
            if (error instanceof HttpErrorResponse && error.status === 403) {
              this.prefsSaveForbidden.set(true);
              this.prefsSaveConflict.set(false);
              this.prefsSaveError.set(errorMessage(error));
            } else {
              this.prefsConflictReloadFailed.set(true);
            }
            resolve();
          },
        });
    });
  }

  private finishBusy(key: 'load' | 'save' | 'export' | 'anonymize'): void {
    if (this.busyKey() === key) {
      this.busy.set(false);
      this.busyKey.set('');
    }
  }

  private isAuthorized(): boolean {
    if (!this.session) return true;
    if (this.session.isAdmin()) return true;
    return !this.sawAuthenticatedSession && this.session.user() === null;
  }

  private isStaleContext(generation: number, patientId: string): boolean {
    if (this.destroyed || generation !== this.contextGeneration) return true;
    if (this.patient().id !== patientId) return true;
    return !this.isAuthorized();
  }

  private cancelInFlightRequests(): void {
    this.prefsSub?.unsubscribe();
    this.prefsSub = null;
    this.exportSub?.unsubscribe();
    this.exportSub = null;
    this.anonymizeSub?.unsubscribe();
    this.anonymizeSub = null;
  }

  private revokeExportUrl(): void {
    if (this.rawExportUrl) {
      URL.revokeObjectURL(this.rawExportUrl);
      this.rawExportUrl = null;
    }
    this.exportDownloadUrl.set(null);
    this.exportDownloadName.set('');
  }

  private resetContext(): void {
    this.contextGeneration++;
    this.cancelInFlightRequests();
    this.revokeExportUrl();
    this.busy.set(false);
    this.busyKey.set('');
    this.resetPreferenceDraft(null);
    this.serverPreferences.set(null);
    this.preferencesSaved.set(false);
    this.prefsLoadError.set(null);
    this.prefsLoadForbidden.set(false);
    this.prefsSaveError.set(null);
    this.prefsSaveConflict.set(false);
    this.prefsSaveForbidden.set(false);
    this.prefsConflictReloadFailed.set(false);
    this.confirmingExport.set(false);
    this.exportStarted.set(false);
    this.exportError.set(null);
    this.exportForbidden.set(false);
    this.confirming.set(false);
    this.anonymizeError.set(null);
  }
}
