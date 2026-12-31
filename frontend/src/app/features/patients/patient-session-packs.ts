import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import { Patient } from '../../core/models';
import { Icon } from '../../shared/icon';
import { LoadError } from '../../shared/load-error';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { ToastService } from '../../shared/ui/toast';
import { dateTimeLabel } from '../../core/clinic-time';
import { PackSeriesBookingDialog } from './pack-series-booking-dialog';

interface PackLedgerEntry {
  kind: string;
  delta: number;
  balanceAfter: number;
  occurredAtUtc: string;
  reason?: string | null;
  appointmentId?: string | null;
}

interface SessionPack {
  id: string;
  name: string;
  serviceId: string | null;
  serviceName: string | null;
  grantedSessions: number;
  consumedSessions: number;
  remainingSessions: number;
  status: 'Active' | 'Exhausted' | 'Expired' | 'Voided';
  purchasedAtUtc: string;
  expiresAtUtc: string | null;
  lowBalance: boolean;
  version: number;
  entries: PackLedgerEntry[];
}

@Component({
  selector: 'gf-patient-session-packs',
  imports: [...UI_PRIMITIVES, FormsModule, Icon, LoadError, PackSeriesBookingDialog, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  // The primitive's p-6 reads as a large void inside the card; keep the empty state compact.
  styles: ['gf-empty-state{padding-block:0.5rem;padding-inline:0}'],
  template: `
    <section gfCard class="mt-6 flex flex-col gap-4 p-4 md:p-6" aria-label="Packs de sessões">
      <header class="flex flex-wrap items-center justify-between gap-2">
        <h2 class="m-0 text-lg font-semibold text-ink">Packs de sessões</h2>
        @if (canSellPack()) {
          <a
            gfButton
            variant="secondary"
            routerLink="/vendas"
            [queryParams]="{ cliente: resolvedPatientId() }"
          >
            Vender pack
          </a>
        }
      </header>

      @if (loading()) {
        <p class="sr-only" role="status">A carregar packs de sessões.</p>
        <div
          class="flex flex-col divide-y divide-line"
          aria-hidden="true"
          data-testid="packs-skeleton"
        >
          @for (row of skeletonCards; track row) {
            <div class="py-4 first:pt-0">
              <gf-skeleton width="half" />
              <gf-skeleton class="mt-3" width="three-quarters" />
            </div>
          }
        </div>
      } @else if (error()) {
        <gf-load-error class="mt-4" (retry)="reload()">{{ error() }}</gf-load-error>
      } @else if (packs().length === 0) {
        <gf-empty-state
          title="Sem packs de sessões."
          description="Este cliente ainda não tem packs de sessões ativos."
        />
      } @else {
        <div class="flex flex-col divide-y divide-line">
          @for (pack of packs(); track pack.id) {
            <article class="py-4 first:pt-0 last:pb-0" [attr.data-pack-id]="pack.id">
              <header class="flex flex-wrap items-start justify-between gap-2">
                <div class="min-w-0">
                  <strong class="block wrap-anywhere">{{ pack.name }}</strong>
                  <span class="text-sm text-muted">{{
                    pack.serviceName || 'Qualquer serviço'
                  }}</span>
                </div>
                <gf-badge [tone]="statusTone(pack.status)">{{ statusLabel(pack.status) }}</gf-badge>
              </header>

              <p class="m-0 mt-2 text-sm text-ink tabular-nums">
                Sessão {{ pack.consumedSessions }} de {{ pack.grantedSessions }} ·
                {{ pack.remainingSessions }} restante(s)
              </p>
              <div class="mt-2 h-2 overflow-hidden rounded bg-subtle" aria-hidden="true">
                <div class="h-full bg-brand-700" [style.width.%]="progress(pack)"></div>
              </div>

              @if (pack.lowBalance) {
                <gf-badge tone="warning" class="mt-2">A renovar em breve</gf-badge>
              }
              @if (pack.expiresAtUtc) {
                <p class="m-0 mt-1 text-xs text-muted">
                  Válido até {{ formatDateTime(pack.expiresAtUtc) }}
                </p>
              }

              <details class="group mt-3">
                <summary
                  class="inline-flex min-h-10 cursor-pointer list-none items-center gap-1.5 text-sm font-medium text-brand-700 [&::-webkit-details-marker]:hidden"
                >
                  <gf-icon
                    name="chevron"
                    class="transition-transform duration-150 ease-out group-open:rotate-90"
                  />
                  <span>Histórico de movimentos</span>
                </summary>
                <ul class="mt-2 flex flex-col gap-1">
                  @for (entry of pack.entries; track $index) {
                    <li class="flex items-center justify-between gap-2 text-sm tabular-nums">
                      <span class="text-muted">
                        {{ kindLabel(entry.kind) }} · {{ formatDateTime(entry.occurredAtUtc) }}
                      </span>
                      <span class="font-medium text-ink">{{ formatDelta(entry.delta) }}</span>
                    </li>
                  } @empty {
                    <li class="text-sm text-muted">Sem movimentos registados.</li>
                  }
                </ul>
              </details>

              @if (adjustSuccess(); as success) {
                @if (success.packId === pack.id) {
                  <gf-alert tone="success" class="mt-3">{{ success.message }}</gf-alert>
                }
              }

              @if (pack.status === 'Active' && pack.remainingSessions > 0 && canSchedule()) {
                <button
                  gfButton
                  variant="secondary"
                  type="button"
                  class="mt-3"
                  [disabled]="seriesPack() !== null"
                  (click)="openSeries(pack)"
                >
                  Marcar série
                </button>
              }

              @if (canAdjust() && (pack.status === 'Active' || pack.status === 'Exhausted')) {
                @if (adjustingId() === pack.id) {
                  <form class="mt-3 flex flex-col gap-2" novalidate (ngSubmit)="submitAdjust(pack)">
                    <label class="flex flex-col gap-1 text-sm font-medium">
                      Ajuste de sessões (inteiro diferente de 0)
                      <input
                        gfField
                        type="number"
                        step="1"
                        name="delta"
                        [ngModel]="adjustDeltaInput"
                        (ngModelChange)="onDeltaChange($event)"
                        [attr.aria-invalid]="adjustDeltaError() ? 'true' : null"
                        [attr.aria-describedby]="
                          adjustDeltaError() ? 'adjust-delta-error-' + pack.id : null
                        "
                        required
                      />
                    </label>
                    @if (adjustDeltaError()) {
                      <p
                        [id]="'adjust-delta-error-' + pack.id"
                        class="m-0 text-sm text-danger"
                        role="alert"
                      >
                        {{ adjustDeltaError() }}
                      </p>
                    }
                    <label class="flex flex-col gap-1 text-sm font-medium">
                      Motivo (3 a 300 caracteres)
                      <textarea
                        gfField
                        rows="2"
                        name="reason"
                        [ngModel]="adjustReasonInput"
                        (ngModelChange)="onReasonChange($event)"
                        [attr.aria-invalid]="adjustReasonError() ? 'true' : null"
                        [attr.aria-describedby]="
                          adjustReasonError() ? 'adjust-reason-error-' + pack.id : null
                        "
                        required
                        minlength="3"
                        maxlength="300"
                      ></textarea>
                    </label>
                    @if (adjustReasonError()) {
                      <p
                        [id]="'adjust-reason-error-' + pack.id"
                        class="m-0 text-sm text-danger"
                        role="alert"
                      >
                        {{ adjustReasonError() }}
                      </p>
                    }
                    @if (adjustError()) {
                      <p class="m-0 text-sm text-danger" role="alert">{{ adjustError() }}</p>
                    }
                    <div class="flex flex-wrap gap-2">
                      <button gfButton variant="primary" type="submit" [disabled]="adjustBusy()">
                        {{ adjustBusy() ? 'A guardar…' : 'Guardar ajuste' }}
                      </button>
                      <button
                        gfButton
                        variant="secondary"
                        type="button"
                        [disabled]="adjustBusy()"
                        (click)="cancelAdjust()"
                      >
                        Cancelar
                      </button>
                    </div>
                  </form>
                } @else {
                  <button
                    gfButton
                    variant="secondary"
                    type="button"
                    class="mt-3"
                    [disabled]="adjustBusy()"
                    (click)="startAdjust(pack.id)"
                  >
                    Ajustar sessões
                  </button>
                }
              }
            </article>
          }
        </div>
      }

      @if (seriesPack(); as pack) {
        @if (resolvedPatientId(); as pid) {
          <gf-pack-series-booking-dialog
            [open]="true"
            [patientId]="pid"
            [pack]="pack"
            (closed)="seriesPack.set(null)"
            (scheduled)="onSeriesScheduled()"
          />
        }
      }
    </section>
  `,
})
export class PatientSessionPacks {
  readonly patientId = input<string | null>(null);
  readonly patient = input<Patient | null>(null);
  readonly id = input<string | null>(null);
  readonly appointmentsScheduled = output<void>();

  private readonly http = inject(HttpClient, { optional: true });
  private readonly session = inject(Session, { optional: true });
  private readonly toast = inject(ToastService);

  readonly packs = signal<SessionPack[]>([]);
  readonly loading = signal(false);
  readonly error = signal('');
  readonly refresh = signal(0);
  readonly adjustingId = signal<string | null>(null);
  readonly adjustBusy = signal(false);
  readonly adjustDeltaError = signal('');
  readonly adjustReasonError = signal('');
  readonly adjustError = signal('');
  readonly adjustSuccess = signal<{ packId: string; message: string } | null>(null);
  readonly seriesPack = signal<SessionPack | null>(null);
  readonly skeletonCards = [1, 2, 3];

  hasUnsavedChanges(): boolean {
    return (
      this.seriesPack() !== null ||
      (this.adjustingId() !== null &&
        (this.adjustDeltaInput !== null || this.adjustReasonInput.length > 0))
    );
  }

  adjustDeltaInput: number | null = null;
  adjustReasonInput = '';

  readonly resolvedPatientId = computed(() => this.patient()?.id ?? this.patientId() ?? this.id());

  readonly canRead = computed(() => {
    const s = this.session;
    if (!s) return true;
    const roles = s.user()?.roles ?? [];
    return roles.includes('Admin') || roles.includes('Reception');
  });

  readonly canAdjust = computed(() => this.session?.isAdmin() ?? false);

  readonly canSell = computed(() => {
    const s = this.session;
    if (!s) return false;
    if (typeof s.can === 'function') return s.can('Finance.Read');
    const user = s.user();
    if (!user) return false;
    if (user.capabilities !== undefined) return user.capabilities.includes('Finance.Read');
    return user.roles.includes('Admin') || user.roles.includes('Reception');
  });

  readonly canSellPack = computed(
    () => this.canSell() && !!this.resolvedPatientId() && (this.patient()?.active ?? true),
  );

  readonly canSchedule = computed(() => {
    const s = this.session;
    if (!s || !(this.patient()?.active ?? true)) return false;
    if (typeof s.can === 'function') return s.can('Appointments.Manage');
    const user = s.user();
    if (!user) return false;
    if (user.capabilities !== undefined) return user.capabilities.includes('Appointments.Manage');
    return user.roles.includes('Admin') || user.roles.includes('Reception');
  });

  constructor() {
    effect((onCleanup) => {
      const pid = this.resolvedPatientId();
      this.refresh();
      const http = this.http;
      if (!pid || !this.canRead() || !http) {
        this.packs.set([]);
        this.loading.set(false);
        this.error.set('');
        return;
      }
      this.loading.set(true);
      this.error.set('');
      const sub = http.get<SessionPack[]>(`/api/session-packs/patients/${pid}`).subscribe({
        next: (items) => {
          this.packs.set(items ?? []);
          this.loading.set(false);
        },
        error: (e) => {
          this.error.set(errorMessage(e));
          this.loading.set(false);
        },
      });
      onCleanup(() => sub.unsubscribe());
    });
  }

  reload(): void {
    this.refresh.update((v) => v + 1);
  }

  openSeries(pack: SessionPack): void {
    if (!this.canSchedule() || this.seriesPack()) return;
    this.seriesPack.set(pack);
  }

  onSeriesScheduled(): void {
    this.seriesPack.set(null);
    this.appointmentsScheduled.emit();
    this.refresh.update((v) => v + 1);
  }

  onDeltaChange(value: number | null): void {
    this.adjustDeltaInput = value;
    this.adjustDeltaError.set('');
  }

  onReasonChange(value: string): void {
    this.adjustReasonInput = value;
    this.adjustReasonError.set('');
  }

  startAdjust(id: string): void {
    if (this.adjustBusy()) return;
    this.adjustingId.set(id);
    this.adjustDeltaInput = null;
    this.adjustReasonInput = '';
    this.adjustDeltaError.set('');
    this.adjustReasonError.set('');
    this.adjustError.set('');
    this.adjustSuccess.set(null);
  }

  cancelAdjust(): void {
    this.adjustingId.set(null);
    this.adjustDeltaError.set('');
    this.adjustReasonError.set('');
    this.adjustError.set('');
    this.adjustSuccess.set(null);
  }

  async submitAdjust(pack: SessionPack): Promise<void> {
    const http = this.http;
    if (!http) return;
    const delta = Number(this.adjustDeltaInput);
    const reason = this.adjustReasonInput.trim();
    const deltaInvalid =
      this.adjustDeltaInput === null ||
      this.adjustDeltaInput === undefined ||
      !Number.isInteger(delta) ||
      delta === 0;
    const reasonInvalid = reason.length < 3 || reason.length > 300;
    this.adjustDeltaError.set(
      deltaInvalid ? 'O ajuste tem de ser um número inteiro diferente de zero.' : '',
    );
    this.adjustReasonError.set(reasonInvalid ? 'O motivo é obrigatório (3 a 300 caracteres).' : '');
    if (deltaInvalid || reasonInvalid) {
      this.adjustError.set('');
      return;
    }
    if (this.adjustBusy()) return;
    this.adjustBusy.set(true);
    this.adjustError.set('');
    this.adjustSuccess.set(null);
    try {
      const updated = await firstValueFrom(
        http.post<SessionPack>(`/api/session-packs/${pack.id}/adjust`, {
          delta,
          reason,
          version: pack.version,
        }),
      );
      const message = `Sessões ajustadas. Saldo: ${updated.remainingSessions} de ${updated.grantedSessions}.`;
      this.adjustingId.set(null);
      this.adjustSuccess.set({ packId: pack.id, message });
      this.toast.show(message, { tone: 'success' });
      this.refresh.update((v) => v + 1);
    } catch (e) {
      if (e instanceof HttpErrorResponse && (e.status === 400 || e.status === 412)) {
        this.adjustError.set(errorMessage(e));
        this.refresh.update((v) => v + 1);
      } else {
        this.adjustError.set(errorMessage(e));
      }
    } finally {
      this.adjustBusy.set(false);
    }
  }

  progress(pack: SessionPack): number {
    if (pack.grantedSessions <= 0) return 0;
    return Math.min(100, Math.max(0, (pack.consumedSessions / pack.grantedSessions) * 100));
  }

  statusLabel(status: SessionPack['status']): string {
    switch (status) {
      case 'Active':
        return 'Ativo';
      case 'Exhausted':
        return 'Esgotado';
      case 'Expired':
        return 'Expirado';
      case 'Voided':
        return 'Anulado';
      default:
        return status;
    }
  }

  statusTone(status: SessionPack['status']): 'success' | 'neutral' | 'warning' | 'danger' | 'info' {
    switch (status) {
      case 'Active':
        return 'success';
      case 'Exhausted':
        return 'neutral';
      case 'Expired':
        return 'warning';
      case 'Voided':
        return 'danger';
      default:
        return 'neutral';
    }
  }

  kindLabel(kind: string): string {
    switch (kind) {
      case 'Purchase':
        return 'Compra';
      case 'Consume':
        return 'Consumo';
      case 'Restore':
        return 'Sessão devolvida';
      case 'Adjust':
        return 'Ajuste';
      case 'Void':
        return 'Anulação';
      default:
        return kind;
    }
  }

  formatDelta(delta: number): string {
    return delta > 0 ? `+${delta}` : `${delta}`;
  }

  formatDateTime(value: string): string {
    return dateTimeLabel(value, this.session?.timeZone() ?? 'Europe/Lisbon');
  }
}
