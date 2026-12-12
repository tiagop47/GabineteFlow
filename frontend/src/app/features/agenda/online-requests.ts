import { HttpErrorResponse } from '@angular/common/http';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
  inject,
  Injector,
  input,
  OnInit,
  output,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { firstValueFrom } from 'rxjs';
import { addDays, dateLabel, localDate, timeLabel, today } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { Session } from '../../core/auth';
import { Icon } from '../../shared/icon';
import { Dialog } from '../../shared/dialog';
import { ListPages, paged } from '../../shared/paged';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { BookingProposal } from '../online-booking/booking-proposal';
import { buildWhatsAppConfirmationUrl } from './whatsapp-link';
import {
  OnlineBookingApi,
  PendingOnlineRequest,
  PublicSlot,
} from '../online-booking/online-booking-api';
import { capitalizeLabel } from '../online-booking/public-chrome';

/**
 * Reception queue of online booking requests (module OnlineBooking). Unverified requests reserve no slot;
 * the reception verifies the contact and approves it only if the slot remains available, or proposes an
 * alternative slot for portal-owned requests.
 */
@Component({
  selector: 'gf-online-requests',
  imports: [ListPages, Dialog, BookingProposal, Icon, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <button
      #requestsTrigger
      gfButton
      aria-haspopup="dialog"
      [class.text-danger]="loadError()"
      (click)="requestsTrigger.focus(); isOpen.set(true)"
    >
      Pedidos · {{ loadError() ? 'Erro' : loadingRequests() ? '…' : requests().length }}
    </button>
    <p class="sr-only" role="status">
      @if (loadingRequests()) {
        A carregar os pedidos de marcação online.
      } @else if (loadError()) {
        Não foi possível carregar os pedidos online. Abra Pedidos para tentar novamente.
      } @else {
        @switch (requests().length) {
          @case (0) {
            Sem pedidos por tratar.
          }
          @case (1) {
            Um pedido por tratar.
          }
          @default {
            {{ requests().length }} pedidos por tratar.
          }
        }
      }
    </p>
    @if (isOpen()) {
      <gf-dialog
        class="online-requests-panel"
        title="Pedidos de marcação online"
        [busy]="busyIds().size > 0"
        (closed)="closePanel(requestsTrigger)"
      >
        <p role="status" class="m-0 text-sm text-muted" [class.mb-3]="confirmation()">
          {{ confirmation() }}
        </p>
        <div
          #requestsBody
          tabindex="-1"
          role="group"
          aria-label="Pedidos por tratar"
          [attr.aria-busy]="loadingRequests()"
        >
          @if (error()) {
            <gf-alert tone="danger" class="mb-3 wrap-anywhere">{{ error() }}</gf-alert>
          }
          @if (loadError()) {
            <gf-alert tone="danger" class="mb-3">
              <p class="m-0 wrap-anywhere">{{ loadError() }}</p>
              <button
                #retryButton
                gfButton
                variant="secondary"
                class="mt-2 aria-disabled:opacity-50"
                [attr.aria-disabled]="loadingRequests() ? 'true' : null"
                (click)="retryLoad()"
              >
                {{ loadingRequests() ? 'A carregar…' : 'Tentar novamente' }}
              </button>
            </gf-alert>
          }
          @if (requests().length) {
            <p class="m-0 mb-1 text-xs text-muted">
              Confirme o contacto antes de aceitar. O horário só fica reservado após aprovação;
              pedidos por aceitar expiram em 24 horas.
            </p>
            <ul class="m-0 flex list-none flex-col divide-y divide-line p-0">
              @for (r of requestPages.items(); track r.id) {
                <li class="flex flex-col gap-2 py-3">
                  <div class="min-w-0 flex-1 wrap-anywhere">
                    <p class="m-0 font-medium">
                      {{ day(r.startsAt) }} · {{ time(r.startsAt) }} – {{ time(r.endsAt) }} ·
                      {{ r.patientName }}
                    </p>
                    <p class="m-0 text-sm text-muted">
                      {{ r.serviceName }} com {{ r.practitionerName }}
                      @if (r.patientPhone) {
                        ·
                        <a gfButton variant="quiet" [href]="'tel:' + r.patientPhone">{{
                          r.patientPhone
                        }}</a>
                      }
                      @if (r.patientEmail) {
                        · {{ r.patientEmail }}
                      }
                    </p>
                    @if (r.proposalStatus === 'Proposed' && r.proposedStartsAt) {
                      <gf-booking-proposal
                        mode="reception"
                        [originalStartsAt]="r.startsAt"
                        [originalEndsAt]="r.endsAt"
                        [proposedStartsAt]="r.proposedStartsAt"
                        [proposedEndsAt]="r.proposedEndsAt ?? null"
                        [expiresAt]="r.proposalExpiresAt ?? null"
                        [timeZone]="timeZone()"
                      />
                    }
                    @if (r.possibleDuplicates?.length) {
                      <fieldset class="m-0 mt-2 border-0 p-0" [disabled]="isBusy(r.id)">
                        <legend class="p-0 text-sm font-medium">
                          Este contacto já existe. Que ficha usar?
                        </legend>
                        <label class="flex min-h-11 cursor-pointer items-center gap-2 text-sm">
                          <input
                            type="radio"
                            [name]="'ficha-' + r.id"
                            [checked]="chosen()[r.id] === null"
                            (change)="choose(r.id, null)"
                          />
                          Criar ficha nova
                        </label>
                        @for (d of r.possibleDuplicates; track d.id) {
                          <label class="flex min-h-11 cursor-pointer items-center gap-2 text-sm">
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
                  <div class="flex flex-wrap gap-2">
                    <button
                      gfButton
                      variant="secondary"
                      [disabled]="isBusy(r.id)"
                      (click)="decline(r)"
                    >
                      Recusar
                    </button>
                    @if (r.canProposeInPortal) {
                      <button
                        gfButton
                        variant="secondary"
                        [disabled]="isBusy(r.id)"
                        (click)="openPropose(r)"
                      >
                        {{
                          r.proposalStatus === 'Proposed'
                            ? 'Alterar proposta'
                            : 'Propor outro horário'
                        }}
                      </button>
                    }
                    @if (whatsappUrl(r); as url) {
                      <a
                        gfButton
                        variant="quiet"
                        [attr.href]="isBusy(r.id) ? null : url"
                        target="_blank"
                        rel="noopener noreferrer"
                        [class.pointer-events-none]="isBusy(r.id)"
                        [class.opacity-50]="isBusy(r.id)"
                        [attr.role]="isBusy(r.id) ? 'link' : null"
                        [attr.aria-disabled]="isBusy(r.id) ? 'true' : null"
                        [attr.tabindex]="isBusy(r.id) ? -1 : null"
                      >
                        <gf-icon name="message" /> WhatsApp
                        <span class="sr-only">
                          — confirmar pedido de {{ r.patientName }} (abre numa nova janela)
                        </span>
                      </a>
                    }
                    <button
                      gfButton
                      variant="secondary"
                      [disabled]="!canApprove(r)"
                      (click)="approve(r)"
                    >
                      Aceitar
                    </button>
                  </div>
                </li>
              }
            </ul>
            <gf-list-pages [list]="requestPages" label="Páginas de pedidos online" />
          } @else if (!loadError() && loadingRequests()) {
            <div class="space-y-2">
              <gf-skeleton width="three-quarters" />
              <gf-skeleton width="half" />
            </div>
          } @else if (!loadError()) {
            <gf-empty-state title="Sem pedidos por tratar" />
          }
        </div>
      </gf-dialog>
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
    @if (proposing(); as request) {
      <gf-dialog
        [title]="
          request.proposalStatus === 'Proposed' ? 'Alterar proposta' : 'Propor outro horário'
        "
        [busy]="isBusy(request.id)"
        (closed)="requestClosePropose()"
      >
        <div class="flex flex-col gap-4">
          <div class="rounded-sm border border-line bg-subtle p-3 text-sm">
            <p class="m-0 font-semibold text-ink">
              {{ request.patientName }} · {{ request.serviceName }}
            </p>
            <p class="m-0 mt-0.5 text-muted">
              {{ request.practitionerName }} · Pedido original: {{ day(request.startsAt) }} ·
              {{ time(request.startsAt) }} – {{ time(request.endsAt) }}
            </p>
            @if (request.proposalStatus === 'Proposed' && request.proposedStartsAt) {
              <p class="m-0 mt-1 text-xs text-ink">
                Proposta atual:
                <strong class="tabular-nums">
                  {{ day(request.proposedStartsAt) }} · {{ time(request.proposedStartsAt) }}
                  @if (request.proposedEndsAt) {
                    – {{ time(request.proposedEndsAt) }}
                  }
                </strong>
                @if (request.proposalExpiresAt) {
                  · válida até {{ day(request.proposalExpiresAt) }} às
                  {{ time(request.proposalExpiresAt) }}
                }
              </p>
            }
          </div>

          <p class="m-0 text-xs text-muted">
            A vaga só fica reservada quando o cliente aceitar na Área de cliente.
          </p>

          @if (proposalError(); as message) {
            <gf-alert tone="danger">{{ message }}</gf-alert>
          }

          <div class="flex flex-wrap items-end gap-2">
            <button
              gfButton
              variant="secondary"
              [disabled]="isBusy(request.id) || proposalDate() <= minProposalDate()"
              (click)="stepProposalDate(-1)"
            >
              Dia anterior
            </button>
            <label class="min-w-0 flex-1">
              <span class="sr-only">Dia da proposta</span>
              <input
                gfField
                #proposalDateInput
                type="date"
                [min]="minProposalDate()"
                [value]="proposalDate()"
                [disabled]="isBusy(request.id)"
                (change)="chooseProposalDate(proposalDateInput.value)"
              />
            </label>
            <button
              gfButton
              variant="secondary"
              [disabled]="isBusy(request.id)"
              (click)="stepProposalDate(1)"
            >
              Dia seguinte
            </button>
          </div>

          <p
            #proposalDayHeadingEl
            tabindex="-1"
            class="m-0 text-sm font-medium text-ink focus-visible:outline-brand-700"
          >
            {{ proposalDayHeading() }}
          </p>

          @if (proposalSearchNotice(); as notice) {
            <p role="status" class="m-0 text-xs text-muted">{{ notice }}</p>
          }

          @if (loadingProposalSlots()) {
            <p role="status" class="m-0 text-sm text-muted">A procurar horários disponíveis…</p>
          } @else if (proposalSlotsError(); as slotsErr) {
            <div class="flex flex-col gap-2">
              <gf-alert tone="danger">{{ slotsErr }}</gf-alert>
              <button
                gfButton
                variant="secondary"
                class="self-start"
                [disabled]="isBusy(request.id)"
                (click)="retryProposalSlots()"
              >
                Tentar novamente
              </button>
            </div>
          } @else if (proposalSlots().length) {
            <div
              class="grid grid-cols-3 gap-2 sm:grid-cols-4"
              role="group"
              aria-label="Horários disponíveis"
            >
              @for (slot of proposalSlots(); track slot.startsAt) {
                <button
                  gfButton
                  variant="secondary"
                  class="tabular-nums aria-pressed:border-brand-700 aria-pressed:bg-brand-100 aria-pressed:text-brand-800"
                  [disabled]="isBusy(request.id)"
                  [attr.aria-pressed]="selectedProposalSlot()?.startsAt === slot.startsAt"
                  (click)="selectProposalSlot(slot)"
                >
                  {{ time(slot.startsAt) }}
                </button>
              }
            </div>
          } @else {
            <div class="flex flex-wrap items-center justify-between gap-2 rounded-sm bg-subtle p-3">
              <p class="m-0 text-sm text-muted">Sem horários livres neste dia.</p>
              <button
                gfButton
                variant="secondary"
                [disabled]="isBusy(request.id)"
                (click)="findNextProposalDay()"
              >
                Procurar próximos dias
              </button>
            </div>
          }

          @if (selectedProposalSlot(); as slot) {
            <p class="m-0 rounded-sm border border-brand-200 bg-brand-50 p-3 text-sm text-ink">
              Novo horário selecionado:
              <strong class="tabular-nums">
                {{ day(slot.startsAt) }} · {{ time(slot.startsAt) }} – {{ time(slot.endsAt) }}
              </strong>
            </p>
          }

          <div class="mt-2 flex flex-wrap justify-end gap-2">
            <button
              gfButton
              variant="secondary"
              [disabled]="isBusy(request.id)"
              (click)="requestClosePropose()"
            >
              Cancelar
            </button>
            <button
              gfButton
              variant="primary"
              [disabled]="!selectedProposalSlot() || isBusy(request.id) || loadingProposalSlots()"
              [attr.aria-busy]="isBusy(request.id) ? 'true' : null"
              (click)="submitProposal()"
            >
              {{
                isBusy(request.id)
                  ? 'A enviar…'
                  : request.proposalStatus === 'Proposed'
                    ? 'Substituir proposta'
                    : 'Enviar proposta'
              }}
            </button>
          </div>
        </div>
        @if (confirmProposalDiscard()) {
          <gf-dialog
            title="Descartar proposta?"
            [busy]="isBusy(request.id)"
            (closed)="confirmProposalDiscard.set(false)"
          >
            <p class="m-0">O horário escolhido ainda não foi enviado e será perdido.</p>
            <div class="mt-6 flex flex-wrap justify-end gap-2">
              <button
                gfButton
                variant="secondary"
                type="button"
                (click)="confirmProposalDiscard.set(false)"
              >
                Continuar a editar
              </button>
              <button gfButton variant="danger" type="button" (click)="discardProposal()">
                Descartar e fechar
              </button>
            </div>
          </gf-dialog>
        }
      </gf-dialog>
    }
  `,
})
export class OnlineRequests implements OnInit {
  readonly timeZone = input.required<string>();
  readonly initiallyOpen = input(false);
  /** Changes on the agenda's periodic refresh, so the count stays current. */
  readonly refresh = input(0);
  /** Emitted when the reception closes the panel. */
  readonly closed = output<void>();
  /** Emitted after accepting, proposing or declining, so the agenda reloads. */
  readonly changed = output<void>();
  private readonly api = inject(OnlineBookingApi);
  private readonly destroy = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly session = inject(Session);
  protected readonly requests = signal<PendingOnlineRequest[]>([]);
  readonly pendingCount = computed(() => this.requests().length);
  protected readonly declining = signal<PendingOnlineRequest | null>(null);
  protected readonly proposing = signal<PendingOnlineRequest | null>(null);
  protected readonly proposalDate = signal('');
  protected readonly proposalSlots = signal<PublicSlot[]>([]);
  protected readonly loadingProposalSlots = signal(false);
  protected readonly proposalSlotsError = signal<string | null>(null);
  protected readonly proposalSearchNotice = signal<string | null>(null);
  protected readonly selectedProposalSlot = signal<PublicSlot | null>(null);
  protected readonly confirmProposalDiscard = signal(false);
  protected readonly proposalError = signal<string | null>(null);
  protected readonly minProposalDate = computed(() => today(this.timeZone()));
  protected readonly proposalDayHeading = computed(() =>
    this.proposalDate() ? capitalizeLabel(dateLabel(this.proposalDate())) : '',
  );
  protected readonly requestPages = paged(() => this.requests());
  protected readonly busyIds = signal<ReadonlySet<string>>(new Set());
  protected readonly error = signal<string | null>(null);
  protected readonly confirmation = signal('');
  protected readonly loadError = signal<string | null>(null);
  protected readonly loadingRequests = signal(false);
  protected readonly isOpen = signal(false);
  protected readonly chosen = signal<Partial<Record<string, string | null>>>({});
  private readonly proposalDayHeadingEl =
    viewChild<ElementRef<HTMLElement>>('proposalDayHeadingEl');
  private readonly requestsBody = viewChild<ElementRef<HTMLElement>>('requestsBody');
  private readonly retryButton = viewChild<ElementRef<HTMLButtonElement>>('retryButton');
  private loadGeneration = 0;
  private proposalSlotsGeneration = 0;

  constructor() {
    effect(() => this.isOpen.set(this.initiallyOpen()));
    let lastRefresh: number | undefined;
    effect(() => {
      const tick = this.refresh();
      const first = lastRefresh === undefined;
      lastRefresh = tick;
      // ngOnInit does the first load; later ticks skip while an action or read is running.
      if (!first && untracked(() => !this.loadingRequests() && !this.busyIds().size))
        void this.load();
    });
  }

  async ngOnInit(): Promise<void> {
    await this.load();
  }

  protected closePanel(trigger: HTMLButtonElement): void {
    this.confirmation.set('');
    this.isOpen.set(false);
    this.closed.emit();
    afterNextRender(() => trigger.focus({ preventScroll: true }), { injector: this.injector });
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

  protected whatsappUrl(request: PendingOnlineRequest): string | null {
    const proposed = request.proposalStatus === 'Proposed' ? request.proposedStartsAt : null;
    return buildWhatsAppConfirmationUrl({
      phone: request.patientPhone,
      patientName: request.patientName,
      startsAt: proposed ?? request.startsAt,
      timeZone: this.timeZone(),
      clinicName: this.session.user()?.clinicName,
      kind: proposed ? 'proposal' : 'pending-request',
    });
  }

  protected choose(request: string, patient: string | null): void {
    this.chosen.update((current) => ({ ...current, [request]: patient }));
  }

  protected canApprove(request: PendingOnlineRequest): boolean {
    if (this.isBusy(request.id)) return false;
    const duplicates = request.possibleDuplicates;
    const choice = this.chosen()[request.id];
    return !duplicates?.length || choice === null || duplicates.some((item) => item.id === choice);
  }

  protected approve(request: PendingOnlineRequest): Promise<void> {
    if (!this.canApprove(request)) return Promise.resolve();
    const existing = request.possibleDuplicates?.length
      ? (this.chosen()[request.id] ?? undefined)
      : undefined;
    return this.act(request, () => this.api.approve(request, existing), 'Pedido aceite.');
  }
  protected decline(request: PendingOnlineRequest): void {
    if (this.isBusy(request.id)) return;
    this.declining.set(request);
  }

  protected openPropose(request: PendingOnlineRequest): void {
    if (!request.canProposeInPortal || this.isBusy(request.id)) return;
    const referenceInstant = request.proposedStartsAt ?? request.startsAt;
    const referenceDay = localDate(referenceInstant, this.timeZone());
    const minDay = this.minProposalDate();
    const initialDate = referenceDay < minDay ? minDay : referenceDay;
    this.proposing.set(request);
    this.proposalDate.set(initialDate);
    this.proposalError.set(null);
    this.proposalSlotsError.set(null);
    this.proposalSearchNotice.set(null);
    this.selectedProposalSlot.set(null);
    this.confirmProposalDiscard.set(false);
    this.proposalSlots.set([]);
    void this.loadProposalSlots(request.id, initialDate);
  }

  protected requestClosePropose(): void {
    const request = this.proposing();
    if (request && this.isBusy(request.id)) return;
    if (this.selectedProposalSlot()) {
      this.confirmProposalDiscard.set(true);
      return;
    }
    this.closePropose();
  }

  protected discardProposal(): void {
    this.confirmProposalDiscard.set(false);
    this.closePropose();
  }

  protected closePropose(): void {
    const request = this.proposing();
    if (request && this.isBusy(request.id)) return;
    this.confirmProposalDiscard.set(false);
    this.proposalSlotsGeneration++;
    this.proposing.set(null);
    this.proposalSlots.set([]);
    this.selectedProposalSlot.set(null);
    this.proposalError.set(null);
    this.proposalSlotsError.set(null);
    this.proposalSearchNotice.set(null);
    this.loadingProposalSlots.set(false);
  }

  protected chooseProposalDate(value: string): void {
    const request = this.proposing();
    if (!request || !value || value < this.minProposalDate() || this.isBusy(request.id)) return;
    this.proposalDate.set(value);
    void this.loadProposalSlots(request.id, value);
  }

  protected stepProposalDate(deltaDays: number): void {
    const current = this.proposalDate();
    if (!current) return;
    const next = addDays(current, deltaDays);
    if (next < this.minProposalDate()) return;
    if (next <= this.minProposalDate()) {
      this.proposalDayHeadingEl()?.nativeElement.focus();
    }
    this.chooseProposalDate(next);
  }

  protected retryProposalSlots(): void {
    const request = this.proposing();
    if (!request || !this.proposalDate() || this.isBusy(request.id)) return;
    this.proposalDayHeadingEl()?.nativeElement.focus();
    void this.loadProposalSlots(request.id, this.proposalDate());
  }

  protected findNextProposalDay(): void {
    const request = this.proposing();
    if (!request || !this.proposalDate() || this.loadingProposalSlots() || this.isBusy(request.id))
      return;
    this.proposalDayHeadingEl()?.nativeElement.focus();
    void this.loadProposalSlots(request.id, addDays(this.proposalDate(), 1), true);
  }

  protected selectProposalSlot(slot: PublicSlot): void {
    this.selectedProposalSlot.set(slot);
    this.proposalError.set(null);
  }

  protected async submitProposal(): Promise<void> {
    const request = this.proposing();
    const slot = this.selectedProposalSlot();
    if (!request || !slot || this.isBusy(request.id) || this.loadingProposalSlots()) return;
    const replacing = request.proposalStatus === 'Proposed';
    this.proposalDayHeadingEl()?.nativeElement.focus();
    this.setBusy(request.id, true);
    this.proposalError.set(null);
    this.error.set(null);
    try {
      await firstValueFrom(
        this.api.propose(request, slot.startsAt).pipe(takeUntilDestroyed(this.destroy)),
      );
      if (this.destroy.destroyed) return;
      this.proposalSlotsGeneration++;
      this.proposing.set(null);
      this.proposalSlots.set([]);
      this.selectedProposalSlot.set(null);
      this.changed.emit();
      this.confirmation.set(replacing ? 'Proposta atualizada.' : 'Proposta enviada.');
    } catch (error) {
      if (this.destroy.destroyed) return;
      const message = errorMessage(error);
      this.proposalError.set(message);
      this.selectedProposalSlot.set(null);
      if (!proposalWasOvertaken(error)) return;
      const reloaded = await this.load();
      if (this.destroy.destroyed) return;
      this.reopenOrCloseProposal(reloaded ? request.id : null, message);
      return;
    } finally {
      this.setBusy(request.id, false);
    }
    await this.load();
  }

  /**
   * After a conflict, keep proposing only if the reload succeeded (`requestId` set) and the
   * request still allows it; a failed reload leaves a stale list, so the modal closes.
   */
  private reopenOrCloseProposal(requestId: string | null, message: string): void {
    const refreshed = requestId ? this.requests().find((item) => item.id === requestId) : undefined;
    if (refreshed && refreshed.canProposeInPortal) {
      this.proposing.set(refreshed);
      void this.loadProposalSlots(refreshed.id, this.proposalDate());
    } else {
      this.proposalSlotsGeneration++;
      this.proposing.set(null);
      this.error.set(message);
    }
  }

  /** The patient cannot ask again, so declining only happens after this confirmation. */
  protected async confirmDecline(): Promise<void> {
    const request = this.declining();
    if (!request || this.isBusy(request.id)) return;
    this.declining.set(null);
    await this.act(request, () => this.api.decline(request), 'Pedido recusado.');
  }

  private async loadProposalSlots(
    requestId: string,
    startDate: string,
    findNext = false,
  ): Promise<void> {
    const generation = ++this.proposalSlotsGeneration;
    this.loadingProposalSlots.set(true);
    this.proposalSlotsError.set(null);
    this.proposalSearchNotice.set(null);
    this.selectedProposalSlot.set(null);
    this.proposalSlots.set([]);
    let lastChecked = '';
    try {
      for (let i = 0; i < (findNext ? 7 : 1); i++) {
        const day = addDays(startDate, i);
        const found = await firstValueFrom(
          this.api.proposalSlots(requestId, day).pipe(takeUntilDestroyed(this.destroy)),
        );
        if (generation !== this.proposalSlotsGeneration || this.destroy.destroyed) return;
        lastChecked = day;
        if (found.length || !findNext) {
          this.proposalDate.set(day);
          this.proposalSlots.set(found);
          if (findNext) {
            this.proposalSearchNotice.set(`Encontrámos horários em ${dateLabel(day)}.`);
          }
          return;
        }
      }
      if (lastChecked) {
        this.proposalDate.set(lastChecked);
        this.proposalSearchNotice.set(
          `Sem horários livres até ${dateLabel(lastChecked)}. Pode escolher outra data.`,
        );
      }
    } catch (error) {
      if (generation === this.proposalSlotsGeneration && !this.destroy.destroyed) {
        this.proposalSlotsError.set(errorMessage(error));
      }
    } finally {
      if (generation === this.proposalSlotsGeneration && !this.destroy.destroyed) {
        this.loadingProposalSlots.set(false);
      }
    }
  }

  private async act(
    request: PendingOnlineRequest,
    call: () => ReturnType<OnlineBookingApi['approve']>,
    message: string,
  ): Promise<void> {
    if (this.isBusy(request.id)) return;
    this.setBusy(request.id, true);
    this.error.set(null);
    const origin =
      typeof document !== 'undefined' && document.activeElement instanceof HTMLElement
        ? document.activeElement
        : null;
    try {
      await firstValueFrom(call());
      this.changed.emit();
      this.confirmation.set(message);
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.setBusy(request.id, false);
      await this.load();
      afterNextRender(() => this.restoreFocus(request.id, origin), { injector: this.injector });
    }
  }

  /** Back to the action's button while its row remains; to the named list once the row is gone. */
  private restoreFocus(id: string, origin: HTMLElement | null): void {
    const active = document.activeElement;
    // The user already moved on: do not steal focus.
    if (active && active !== document.body && active !== origin) return;
    if (origin?.isConnected && this.requests().some((item) => item.id === id))
      origin.focus({ preventScroll: true });
    else this.requestsBody()?.nativeElement.focus({ preventScroll: true });
  }

  private setBusy(id: string, busy: boolean): void {
    this.busyIds.update((ids) => {
      const next = new Set(ids);
      if (busy) next.add(id);
      else next.delete(id);
      return next;
    });
  }

  protected retryLoad(): void {
    if (!this.loadingRequests()) void this.load();
  }

  /** Resolves true only when this call's response is the one now shown. */
  private async load(): Promise<boolean> {
    this.loadingRequests.set(true);
    const generation = ++this.loadGeneration;
    try {
      const items = await firstValueFrom(this.api.pending());
      if (generation === this.loadGeneration) {
        const retry = this.retryButton()?.nativeElement;
        if (retry && retry.ownerDocument.activeElement === retry)
          this.requestsBody()?.nativeElement.focus({ preventScroll: true });
        this.requests.set(items);
        this.loadError.set(null);
        return true;
      }
    } catch (error) {
      if (generation === this.loadGeneration) {
        this.loadError.set(errorMessage(error));
      }
    } finally {
      if (generation === this.loadGeneration) this.loadingRequests.set(false);
    }
    return false;
  }
}

/** Conflict, stale version or vanished request: the list must be reloaded before deciding. */
function proposalWasOvertaken(error: unknown): boolean {
  const status = error instanceof HttpErrorResponse ? error.status : 0;
  return status === 409 || status === 412 || status === 404;
}
