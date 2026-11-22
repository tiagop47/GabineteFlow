import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  input,
  signal,
} from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { HttpErrorResponse } from '@angular/common/http';
import { Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import { Patient } from '../../core/models';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';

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
  imports: [...UI_PRIMITIVES, FormsModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="flex flex-col gap-3" aria-label="Packs de sessões">
      <h2 class="m-0 text-lg font-semibold text-ink">Packs de sessões</h2>

      @if (loading()) {
        <p class="sr-only" role="status">A carregar packs de sessões.</p>
        <div class="flex flex-col gap-3" aria-hidden="true" data-testid="packs-skeleton">
          @for (row of skeletonCards; track row) {
            <div gfCard class="rounded-md border border-line bg-surface p-4">
              <gf-skeleton width="half" />
              <gf-skeleton class="mt-3" width="three-quarters" />
            </div>
          }
        </div>
      } @else if (error()) {
        <gf-alert tone="danger" class="mt-4">{{ error() }}</gf-alert>
        <button gfButton variant="secondary" type="button" class="mt-3" (click)="reload()">
          Tentar novamente
        </button>
      } @else if (packs().length === 0) {
        <gf-empty-state
          title="Sem packs de sessões."
          description="Este cliente ainda não tem packs de sessões ativos."
        />
      } @else {
        <div class="flex flex-col gap-3">
          @for (pack of packs(); track pack.id) {
            <article gfCard class="rounded-md border border-line bg-surface p-4">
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

              <details class="mt-3">
                <summary class="cursor-pointer text-sm font-medium text-brand-700">
                  Histórico de movimentos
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

              @if (canAdjust() && (pack.status === 'Active' || pack.status === 'Exhausted')) {
                @if (adjustingId() === pack.id) {
                  <form class="mt-3 flex flex-col gap-2" (ngSubmit)="submitAdjust(pack)">
                    <label class="flex flex-col gap-1 text-sm font-medium">
                      Ajuste de sessões (inteiro diferente de 0)
                      <input
                        gfField
                        type="number"
                        step="1"
                        name="delta"
                        [ngModel]="adjustDeltaInput"
                        (ngModelChange)="adjustDeltaInput = $event"
                        required
                      />
                    </label>
                    <label class="flex flex-col gap-1 text-sm font-medium">
                      Motivo (3 a 300 caracteres)
                      <textarea
                        gfField
                        rows="2"
                        name="reason"
                        [ngModel]="adjustReasonInput"
                        (ngModelChange)="adjustReasonInput = $event"
                        required
                        minlength="3"
                        maxlength="300"
                      ></textarea>
                    </label>
                    @if (adjustError()) {
                      <gf-alert tone="danger">{{ adjustError() }}</gf-alert>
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
    </section>
  `,
})
export class PatientSessionPacks {
  readonly patientId = input<string | null>(null);
  readonly patient = input<Patient | null>(null);
  readonly id = input<string | null>(null);

  private readonly http = inject(HttpClient, { optional: true });
  private readonly session = inject(Session, { optional: true });

  readonly packs = signal<SessionPack[]>([]);
  readonly loading = signal(false);
  readonly error = signal('');
  readonly refresh = signal(0);
  readonly adjustingId = signal<string | null>(null);
  readonly adjustBusy = signal(false);
  readonly adjustError = signal('');
  readonly skeletonCards = [1, 2, 3];

  adjustDeltaInput: number | null = null;
  adjustReasonInput = '';

  private readonly resolvedPatientId = computed(
    () => this.patient()?.id ?? this.patientId() ?? this.id(),
  );

  readonly canRead = computed(() => {
    const s = this.session;
    if (!s) return true;
    const roles = s.user()?.roles ?? [];
    return roles.includes('Admin') || roles.includes('Reception');
  });

  readonly canAdjust = computed(() => this.session?.isAdmin() ?? false);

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

  startAdjust(id: string): void {
    if (this.adjustBusy()) return;
    this.adjustingId.set(id);
    this.adjustDeltaInput = null;
    this.adjustReasonInput = '';
    this.adjustError.set('');
  }

  cancelAdjust(): void {
    this.adjustingId.set(null);
    this.adjustError.set('');
  }

  async submitAdjust(pack: SessionPack): Promise<void> {
    const http = this.http;
    if (!http) return;
    const delta = Number(this.adjustDeltaInput);
    const reason = this.adjustReasonInput.trim();
    if (!Number.isInteger(delta) || delta === 0) {
      this.adjustError.set('O ajuste tem de ser um número inteiro diferente de zero.');
      return;
    }
    if (reason.length < 3 || reason.length > 300) {
      this.adjustError.set('O motivo é obrigatório (3 a 300 caracteres).');
      return;
    }
    if (this.adjustBusy()) return;
    this.adjustBusy.set(true);
    this.adjustError.set('');
    try {
      await firstValueFrom(
        http.post<SessionPack>(`/api/session-packs/${pack.id}/adjust`, {
          delta,
          reason,
          version: pack.version,
        }),
      );
      this.adjustingId.set(null);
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
    const tz = this.session?.timeZone() ?? 'Europe/Lisbon';
    try {
      return new Date(value).toLocaleString('pt-PT', { timeZone: tz });
    } catch {
      return value;
    }
  }
}
