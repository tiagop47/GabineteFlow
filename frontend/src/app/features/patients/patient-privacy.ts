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
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { FormsModule } from '@angular/forms';
import { DomSanitizer, SafeUrl } from '@angular/platform-browser';
import { Subscription } from 'rxjs';
import { Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import { Patient } from '../../core/models';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';

interface CommunicationPreferences {
  transactionalSmsAllowed: boolean;
  transactionalEmailAllowed: boolean;
  promotionalSmsConsent: boolean;
  promotionalEmailConsent: boolean;
  birthdaySmsAllowed: boolean;
  updatedAt: string | null;
  updatedBy: string | null;
  version: number;
}

const preferenceFields = [
  { key: 'transactionalSmsAllowed', label: 'SMS sobre marcações' },
  { key: 'transactionalEmailAllowed', label: 'Email sobre marcações' },
  { key: 'birthdaySmsAllowed', label: 'SMS de aniversário' },
  { key: 'promotionalSmsConsent', label: 'Campanhas por SMS' },
  { key: 'promotionalEmailConsent', label: 'Campanhas por email' },
] as const;
type PreferenceField = (typeof preferenceFields)[number];
type PreferenceKey = PreferenceField['key'];

/** GDPR rights of the patient (Admin): export everything held, or anonymize the identity.
 * Clinical and financial records stay, as the law requires, without an identifiable owner. */
@Component({
  selector: 'gf-patient-privacy',
  imports: [...UI_PRIMITIVES, FormsModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section
      gfCard
      class="mt-6 flex flex-col gap-3 p-4"
      aria-labelledby="communications-preferences-title"
    >
      <h2 id="communications-preferences-title" class="m-0 text-sm font-semibold">
        Preferências de comunicação
      </h2>
      <p class="m-0 text-sm text-muted">
        Aplicam-se a todos os gabinetes desta organização. Por omissão, o cliente recebe os avisos
        sobre marcações: desmarque se recusar. Guardar preferências não envia mensagens.
      </p>
      <div>
        <button
          gfButton
          variant="secondary"
          type="button"
          [disabled]="busy() || prefsLoadForbidden()"
          (click)="loadPreferences()"
        >
          {{ busyKey() === 'load' ? 'A carregar…' : 'Consultar preferências' }}
        </button>
      </div>
      @if (prefsLoadError()) {
        <gf-alert tone="danger">{{ prefsLoadError() }}</gf-alert>
        @if (!prefsLoadForbidden()) {
          <div>
            <button
              gfButton
              variant="secondary"
              type="button"
              [disabled]="busy()"
              (click)="loadPreferences()"
            >
              Tentar novamente
            </button>
          </div>
        }
      }
      @if (preferences(); as prefs) {
        <form class="flex flex-col gap-3" (ngSubmit)="savePreferences()">
          <fieldset
            class="flex flex-col gap-2"
            [disabled]="busy() || !patient().active || prefsSaveForbidden()"
          >
            <legend class="text-sm font-semibold">Marcações, lembretes e aniversário</legend>
            <label class="flex items-center gap-2 text-sm"
              ><input
                type="checkbox"
                name="transactionalSms"
                [ngModel]="prefs.transactionalSmsAllowed"
                (ngModelChange)="editPreference('transactionalSmsAllowed', $event)"
                [disabled]="hasPreferenceConflict('transactionalSmsAllowed')"
              />
              Permitir SMS sobre marcações</label
            >
            <label class="flex items-center gap-2 text-sm"
              ><input
                type="checkbox"
                name="transactionalEmail"
                [ngModel]="prefs.transactionalEmailAllowed"
                (ngModelChange)="editPreference('transactionalEmailAllowed', $event)"
                [disabled]="hasPreferenceConflict('transactionalEmailAllowed')"
              />
              Permitir email sobre marcações</label
            >
            <label class="flex items-center gap-2 text-sm"
              ><input
                type="checkbox"
                name="birthdaySms"
                [ngModel]="prefs.birthdaySmsAllowed"
                (ngModelChange)="editPreference('birthdaySmsAllowed', $event)"
                [disabled]="hasPreferenceConflict('birthdaySmsAllowed')"
              />
              Permitir SMS de aniversário</label
            >
          </fieldset>
          <fieldset
            class="flex flex-col gap-2"
            [disabled]="busy() || !patient().active || prefsSaveForbidden()"
          >
            <legend class="text-sm font-semibold">Campanhas promocionais</legend>
            <label class="flex items-center gap-2 text-sm"
              ><input
                type="checkbox"
                name="promotionalSms"
                [ngModel]="prefs.promotionalSmsConsent"
                (ngModelChange)="editPreference('promotionalSmsConsent', $event)"
                [disabled]="hasPreferenceConflict('promotionalSmsConsent')"
              />
              Consentimento para campanhas por SMS</label
            >
            <label class="flex items-center gap-2 text-sm"
              ><input
                type="checkbox"
                name="promotionalEmail"
                [ngModel]="prefs.promotionalEmailConsent"
                (ngModelChange)="editPreference('promotionalEmailConsent', $event)"
                [disabled]="hasPreferenceConflict('promotionalEmailConsent')"
              />
              Consentimento para campanhas por email</label
            >
          </fieldset>
          <p class="m-0 text-sm text-muted">
            O consentimento promocional é independente dos avisos sobre marcações e pode ser
            retirado em qualquer altura.
          </p>
          @if (prefsSaveError()) {
            <gf-alert tone="danger">{{ prefsSaveError() }}</gf-alert>
            @if (prefsSaveConflict()) {
              @if (serverPreferences(); as latest) {
                <div
                  class="flex flex-col gap-2 rounded-md border border-line bg-canvas p-3 text-sm"
                  data-testid="preferences-conflict-summary"
                >
                  <p class="m-0 font-semibold text-ink">
                    Versão atual guardada no servidor (as suas alterações continuam no formulário):
                  </p>
                  <ul class="m-0 flex flex-col gap-1 pl-5 text-muted">
                    <li>
                      SMS sobre marcações:
                      <strong class="text-ink">{{
                        latest.transactionalSmsAllowed ? 'Permitido' : 'Recusado'
                      }}</strong>
                    </li>
                    <li>
                      Email sobre marcações:
                      <strong class="text-ink">{{
                        latest.transactionalEmailAllowed ? 'Permitido' : 'Recusado'
                      }}</strong>
                    </li>
                    <li>
                      SMS de aniversário:
                      <strong class="text-ink">{{
                        latest.birthdaySmsAllowed ? 'Permitido' : 'Recusado'
                      }}</strong>
                    </li>
                    <li>
                      Campanhas por SMS:
                      <strong class="text-ink">{{
                        latest.promotionalSmsConsent ? 'Com consentimento' : 'Sem consentimento'
                      }}</strong>
                    </li>
                    <li>
                      Campanhas por email:
                      <strong class="text-ink">{{
                        latest.promotionalEmailConsent ? 'Com consentimento' : 'Sem consentimento'
                      }}</strong>
                    </li>
                  </ul>
                  @for (field of preferenceConflicts(); track field.key) {
                    <fieldset class="flex flex-col gap-2" [disabled]="busy() || !patient().active">
                      <legend class="font-semibold">{{ field.label }} mudou dos dois lados</legend>
                      <p class="m-0">
                        @if (latest[field.key] === prefs[field.key]) {
                          O valor atual coincide com a sua escolha. Confirme para continuar.
                        } @else {
                          Valor atual: {{ latest[field.key] ? 'Sim' : 'Não' }}. A sua escolha:
                          {{ prefs[field.key] ? 'Sim' : 'Não' }}.
                        }
                      </p>
                      <div class="flex flex-wrap gap-2">
                        <button
                          gfButton
                          variant="secondary"
                          type="button"
                          (click)="resolvePreference(field.key, false)"
                        >
                          {{
                            latest[field.key] === prefs[field.key]
                              ? 'Confirmar valor atual'
                              : 'Manter valor atual'
                          }}
                        </button>
                        @if (latest[field.key] !== prefs[field.key]) {
                          <button
                            gfButton
                            variant="secondary"
                            type="button"
                            (click)="resolvePreference(field.key, true)"
                          >
                            Aplicar a minha escolha
                          </button>
                        }
                      </div>
                    </fieldset>
                  }
                  <div>
                    <button
                      gfButton
                      variant="secondary"
                      type="button"
                      [disabled]="busy()"
                      (click)="applyServerPreferences()"
                    >
                      Usar versão atual
                    </button>
                  </div>
                </div>
              } @else if (prefsConflictReloadFailed() && !prefsSaveForbidden()) {
                <div>
                  <button
                    gfButton
                    variant="secondary"
                    type="button"
                    [disabled]="busy()"
                    (click)="reloadConflictPreferences()"
                  >
                    Carregar versão atual
                  </button>
                </div>
              } @else if (!prefsSaveForbidden()) {
                <p class="m-0 text-sm text-muted" role="status">A carregar a versão atual…</p>
              }
            } @else if (!prefsSaveForbidden()) {
              <div>
                <button
                  gfButton
                  variant="secondary"
                  type="button"
                  [disabled]="busy() || !patient().active"
                  (click)="savePreferences()"
                >
                  Tentar novamente
                </button>
              </div>
            }
          }
          <div>
            <button
              gfButton
              type="submit"
              [disabled]="
                busy() ||
                !patient().active ||
                prefsSaveForbidden() ||
                (prefsSaveConflict() && !serverPreferences()) ||
                preferenceConflicts().length > 0
              "
            >
              {{ busyKey() === 'save' ? 'A guardar…' : 'Guardar preferências' }}
            </button>
          </div>
        </form>
      }
      @if (preferencesSaved()) {
        <gf-alert tone="success">Preferências guardadas.</gf-alert>
      }
    </section>
    <section gfCard class="mt-6 flex flex-col gap-3 p-4" aria-labelledby="privacy-title">
      <h2 id="privacy-title" class="m-0 text-sm font-semibold">Dados pessoais (RGPD)</h2>
      <p class="m-0 text-sm text-muted">
        Exportar reúne os dados disponíveis para o seu acesso. Anonimizar remove os dados da ficha e
        as cópias nas mensagens. O histórico clínico e financeiro é conservado; dados pessoais
        escritos em notas e cópias de segurança anteriores exigem revisão própria.
      </p>
      <div class="flex flex-wrap gap-2">
        <button
          gfButton
          variant="secondary"
          type="button"
          [disabled]="busy()"
          (click)="requestExport()"
        >
          {{ busyKey() === 'export' ? 'A exportar…' : 'Exportar dados' }}
        </button>
        @if (patient().active) {
          <button
            gfButton
            variant="danger"
            type="button"
            [disabled]="busy()"
            (click)="toggleAnonymize()"
          >
            {{ busyKey() === 'anonymize' ? 'A anonimizar…' : 'Anonimizar cliente' }}
          </button>
        }
      </div>
      @if (confirmingExport()) {
        <div class="flex flex-col gap-2">
          <p class="m-0 text-sm text-muted">
            O ficheiro reúne todos os dados pessoais guardados sobre o cliente. Descarregar agora?
          </p>
          @if (exportError()) {
            <gf-alert tone="danger">{{ exportError() }}</gf-alert>
            @if (!exportForbidden()) {
              <div>
                <button
                  gfButton
                  variant="secondary"
                  type="button"
                  [disabled]="busy()"
                  (click)="export()"
                >
                  Tentar novamente
                </button>
              </div>
            }
          }
          <div class="flex flex-wrap gap-2">
            <button
              gfButton
              variant="secondary"
              type="button"
              [disabled]="busy() && busyKey() !== 'export'"
              (click)="cancelExport()"
            >
              Cancelar
            </button>
            <button
              gfButton
              variant="primary"
              type="button"
              [disabled]="busy() || exportForbidden()"
              (click)="export()"
            >
              {{ busyKey() === 'export' ? 'A exportar…' : 'Descarregar' }}
            </button>
          </div>
        </div>
      }
      @if (exportStarted()) {
        <gf-alert tone="success">
          Transferência iniciada.
          @if (exportDownloadUrl(); as href) {
            <a
              class="ml-1 font-medium text-current underline"
              [href]="href"
              [attr.download]="exportDownloadName()"
            >
              Descarregar ficheiro
            </a>
          }
        </gf-alert>
      }
      @if (confirming()) {
        <div class="flex flex-col gap-2">
          <label class="flex flex-col gap-1 text-sm font-medium">
            Escreva «{{ patient().name }}» para confirmar. Não é reversível.
            <input gfField #confirm autocomplete="off" />
          </label>
          @if (anonymizeError()) {
            <gf-alert tone="danger">{{ anonymizeError() }}</gf-alert>
          }
          <div class="flex flex-wrap gap-2">
            <button
              gfButton
              variant="secondary"
              type="button"
              [disabled]="busy()"
              (click)="cancelAnonymize()"
            >
              Cancelar
            </button>
            <button
              gfButton
              variant="danger"
              type="button"
              [disabled]="busy()"
              (click)="anonymize(confirm.value)"
            >
              {{ busyKey() === 'anonymize' ? 'A anonimizar…' : 'Confirmar anonimização' }}
            </button>
          </div>
        </div>
      }
    </section>
  `,
})
export class PatientPrivacy {
  private readonly http = inject(HttpClient);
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
  private readonly editedPreferences = new Set<PreferenceKey>();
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

    const merged = { ...latest };
    const conflicts: PreferenceField[] = [];
    for (const field of preferenceFields) {
      const { key } = field;
      if (!this.editedPreferences.has(key)) continue;
      if (baseline[key] !== latest[key]) conflicts.push(field);
      if (draft[key] === latest[key]) this.editedPreferences.delete(key);
      else merged[key] = draft[key];
    }
    this.preferencesBaseline = latest;
    this.preferences.set(merged);
    this.preferenceConflicts.set(conflicts);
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
      this.prefsSub = this.http
        .get<CommunicationPreferences>(`/api/patients/${patientId}/communication-preferences`)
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
      this.prefsSub = this.http
        .put<CommunicationPreferences>(`/api/patients/${patientId}/communication-preferences`, {
          transactionalSmsAllowed: preferences.transactionalSmsAllowed,
          transactionalEmailAllowed: preferences.transactionalEmailAllowed,
          promotionalSmsConsent: preferences.promotionalSmsConsent,
          promotionalEmailConsent: preferences.promotionalEmailConsent,
          birthdaySmsAllowed: preferences.birthdaySmsAllowed,
          version: preferences.version,
        })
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
      this.exportSub = this.http
        .get(`/api/patients/${patientId}/export`, { responseType: 'blob' })
        .subscribe({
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
      this.anonymizeSub = this.http
        .post(`/api/patients/${patient.id}/anonymize`, {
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
      this.prefsSub = this.http
        .get<CommunicationPreferences>(`/api/patients/${patientId}/communication-preferences`)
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
