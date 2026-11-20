import {
  ChangeDetectionStrategy,
  Component,
  inject,
  input,
  OnInit,
  output,
  signal,
} from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { timeLabel } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { Dialog } from '../../shared/dialog';
import { ListPages, paged } from '../../shared/paged';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { ToastService } from '../../shared/ui/toast';
import { OnlineBookingApi, PendingOnlineRequest } from '../online-booking/online-booking-api';

/**
 * Reception queue of online booking requests (module OnlineBooking). Unverified requests reserve no slot;
 * the reception verifies the contact and approves it only if the slot remains available.
 */
@Component({
  selector: 'gf-online-requests',
  imports: [ListPages, Dialog, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (requests().length > 0 || error()) {
      <section gfCard class="mb-6 p-4 md:p-6" aria-labelledby="online-requests-title">
        <h2
          id="online-requests-title"
          class="m-0 mb-3 flex items-center gap-2 text-lg font-semibold"
        >
          Pedidos de marcação online <gf-badge tone="info">{{ requests().length }}</gf-badge>
        </h2>
        @if (error()) {
          <gf-alert tone="danger" class="mb-3">{{ error() }}</gf-alert>
        }
        <p class="text-sm text-muted">
          Confirme o contacto antes de aceitar. O horário só fica reservado após aprovação; pedidos
          por aceitar expiram em 24 horas.
        </p>
        <ul class="m-0 flex list-none flex-col divide-y divide-line p-0">
          @for (r of requestPages.items(); track r.id) {
            <li class="flex flex-col gap-3 py-3 md:flex-row md:items-center md:justify-between">
              <div class="min-w-0">
                <p class="m-0 font-medium">
                  {{ day(r.startsAt) }} · {{ time(r.startsAt) }} – {{ time(r.endsAt) }} ·
                  {{ r.patientName }}
                </p>
                <p class="m-0 text-sm text-muted">
                  {{ r.serviceName }} com {{ r.practitionerName }}
                  @if (r.patientPhone) {
                    ·
                    <a class="font-medium text-brand-700" [href]="'tel:' + r.patientPhone">{{
                      r.patientPhone
                    }}</a>
                  }
                  @if (r.patientEmail) {
                    · {{ r.patientEmail }}
                  }
                </p>
                @if (r.possibleDuplicates?.length) {
                  <fieldset class="m-0 mt-2 border-0 p-0">
                    <legend class="p-0 text-sm font-medium">
                      Este contacto já existe. Que ficha usar?
                    </legend>
                    <label class="mt-1 flex items-center gap-2 text-sm">
                      <input
                        type="radio"
                        [name]="'ficha-' + r.id"
                        [checked]="!chosen()[r.id]"
                        (change)="choose(r.id, null)"
                      />
                      Criar ficha nova
                    </label>
                    @for (d of r.possibleDuplicates; track d.id) {
                      <label class="mt-1 flex items-center gap-2 text-sm">
                        <input
                          type="radio"
                          [name]="'ficha-' + r.id"
                          [checked]="chosen()[r.id] === d.id"
                          (change)="choose(r.id, d.id)"
                        />
                        {{ d.name }}
                        @if (d.phone) {
                          · {{ d.phone }}
                        }
                        @if (d.email) {
                          · {{ d.email }}
                        }
                      </label>
                    }
                  </fieldset>
                }
              </div>
              <div class="flex gap-2">
                <button gfButton variant="secondary" [disabled]="isBusy(r.id)" (click)="decline(r)">
                  Recusar
                </button>
                <button gfButton variant="primary" [disabled]="isBusy(r.id)" (click)="approve(r)">
                  Aceitar
                </button>
              </div>
            </li>
          }
        </ul>
        <gf-list-pages [list]="requestPages" label="Páginas de pedidos online" />
      </section>
    }
    @if (declining(); as request) {
      <gf-dialog title="Recusar pedido" [busy]="isBusy(request.id)" (closed)="declining.set(null)">
        <p class="m-0">
          Recusar o pedido de <strong>{{ request.patientName }}</strong> para
          {{ day(request.startsAt) }} às {{ time(request.startsAt) }}? O horário não fica reservado
          e o pedido deixa de aparecer nesta lista. Não é possível anular esta decisão.
        </p>
        <div class="mt-6 flex flex-wrap justify-end gap-2">
          <button
            gfButton
            variant="secondary"
            [disabled]="isBusy(request.id)"
            (click)="declining.set(null)"
          >
            Manter pedido
          </button>
          <button
            gfButton
            variant="danger"
            [disabled]="isBusy(request.id)"
            (click)="confirmDecline()"
          >
            {{ isBusy(request.id) ? 'A recusar…' : 'Recusar pedido' }}
          </button>
        </div>
      </gf-dialog>
    }
  `,
})
export class OnlineRequests implements OnInit {
  readonly timeZone = input.required<string>();
  /** Emitted after accepting or declining, so the agenda reloads. */
  readonly changed = output<void>();
  private readonly api = inject(OnlineBookingApi);
  private readonly toast = inject(ToastService);
  protected readonly requests = signal<PendingOnlineRequest[]>([]);
  protected readonly declining = signal<PendingOnlineRequest | null>(null);
  protected readonly requestPages = paged(() => this.requests());
  protected readonly busyIds = signal<ReadonlySet<string>>(new Set());
  protected readonly error = signal<string | null>(null);
  protected readonly chosen = signal<Record<string, string | null>>({});
  private loadGeneration = 0;

  async ngOnInit(): Promise<void> {
    await this.load();
  }

  protected isBusy(id: string): boolean {
    return this.busyIds().has(id);
  }

  protected time(instant: string): string {
    return timeLabel(instant, this.timeZone());
  }
  protected day(instant: string): string {
    return new Intl.DateTimeFormat('pt-PT', {
      timeZone: this.timeZone(),
      weekday: 'short',
      day: 'numeric',
      month: 'short',
    }).format(new Date(instant));
  }

  protected choose(request: string, patient: string | null): void {
    this.chosen.update((current) => ({ ...current, [request]: patient }));
  }

  protected approve(request: PendingOnlineRequest): Promise<void> {
    if (this.isBusy(request.id)) return Promise.resolve();
    const existing = this.chosen()[request.id] ?? undefined;
    return this.act(request, () => this.api.approve(request, existing), 'Pedido aceite.');
  }
  protected decline(request: PendingOnlineRequest): void {
    if (this.isBusy(request.id)) return;
    this.declining.set(request);
  }

  /** The patient cannot ask again, so declining only happens after this confirmation. */
  protected async confirmDecline(): Promise<void> {
    const request = this.declining();
    if (!request || this.isBusy(request.id)) return;
    this.declining.set(null);
    await this.act(request, () => this.api.decline(request), 'Pedido recusado.');
  }

  private async act(
    request: PendingOnlineRequest,
    call: () => ReturnType<OnlineBookingApi['approve']>,
    message: string,
  ): Promise<void> {
    if (this.isBusy(request.id)) return;
    this.busyIds.update((ids) => {
      const next = new Set(ids);
      next.add(request.id);
      return next;
    });
    this.error.set(null);
    try {
      await firstValueFrom(call());
      this.changed.emit();
      this.toast.show(message, {
        tone: 'success',
      });
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busyIds.update((ids) => {
        const next = new Set(ids);
        next.delete(request.id);
        return next;
      });
      await this.load();
    }
  }

  private async load(): Promise<void> {
    const generation = ++this.loadGeneration;
    try {
      const items = await firstValueFrom(this.api.pending());
      if (generation === this.loadGeneration) this.requests.set(items);
    } catch (error) {
      if (generation === this.loadGeneration) this.error.set(errorMessage(error));
    }
  }
}
