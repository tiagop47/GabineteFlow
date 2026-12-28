import { HttpErrorResponse } from '@angular/common/http';
import { computed, effect, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { firstValueFrom } from 'rxjs';
import {
  buildAppointmentIcs,
  buildGoogleCalendarUrl,
  calendarEventFilename,
  downloadIcsFile,
  type CalendarAppointmentInput,
} from './calendar-export';
import type { PortalRequestItem, PortalRequests } from './online-booking-api';
import type { PortalContext } from './patient-portal-context';
import {
  appointmentRange,
  groupPortalRequests,
  isActionableProposal,
  isProposalActiveAt,
  rebookableStatuses,
  statusBadge,
  uniqueIdByName,
} from './patient-portal-helpers';

export interface ProposalFeedback {
  tone: 'info' | 'success' | 'warning' | 'danger';
  message: string;
  rebookParams?: Record<string, string> | null;
}

export interface CalendarActionMeta {
  event: CalendarAppointmentInput;
  googleUrl: string | null;
  accessibleWhen: string;
}

export interface PortalRequestView {
  actionable: boolean;
  badge: ReturnType<typeof statusBadge>;
}

// setTimeout overflows above 2^31-1 ms; longer waits re-arm on each tick.
const maxTimerDelay = 2_147_483_647;

export interface PortalRequestsHooks {
  focusHeading(): void;
  closePreIntake(afterClose: () => void): void;
}

/** «Os meus pedidos»: paging, refresh, proposal answers and calendar export. */
export class PortalRequestsState {
  readonly requests = signal<PortalRequests | null>(null);
  readonly loadedPage = signal<number | null>(null);
  readonly loadingRequests = signal(false);
  readonly requestsError = signal(false);
  readonly requestsStatus = signal('');
  readonly requestedPage = signal(1);
  readonly showRequestsPagination = signal(false);
  readonly proposalActions = signal<Readonly<Record<string, 'accept' | 'decline'>>>({});
  readonly proposalFeedback = signal<ProposalFeedback | null>(null);

  readonly currentPageRequests = computed(() =>
    this.loadedPage() === this.requestedPage() ? this.requests() : null,
  );
  readonly refreshingRequests = computed(
    () => this.loadingRequests() && this.currentPageRequests() !== null,
  );
  readonly groupedRequests = computed(() => {
    const result = this.currentPageRequests();
    if (!result) return { upcoming: [], past: [] };
    return groupPortalRequests(result.items);
  });
  // Bumped when a proposal deadline passes, so expiry is not left to incidental change detection.
  private readonly clock = signal(0);
  /** Per-request actions and badge, recomputed when the list changes or a deadline passes. */
  readonly requestViews = computed<ReadonlyMap<string, PortalRequestView>>(() => {
    this.clock();
    const now = Date.now();
    const views = new Map<string, PortalRequestView>();
    for (const item of this.currentPageRequests()?.items ?? []) {
      views.set(item.id, {
        actionable: isActionableProposal(item, now),
        badge: statusBadge(item, now),
      });
    }
    return views;
  });
  readonly hasActionableProposal = computed(() => {
    const views = this.requestViews();
    return this.groupedRequests().upcoming.some((item) => views.get(item.id)?.actionable);
  });
  // Created in the container's injection context, so the timer dies with the component.
  private readonly expiryTimer = effect((onCleanup) => {
    this.clock();
    const now = Date.now();
    let next = Infinity;
    for (const item of this.currentPageRequests()?.items ?? []) {
      if (item.status !== 'Proposed' || !isProposalActiveAt(item, now)) continue;
      // Inactive once the deadline is reached or the proposed start is in the past.
      const expiresAt = item.proposalExpiresAt ? Date.parse(item.proposalExpiresAt) : Infinity;
      next = Math.min(next, expiresAt, Date.parse(item.proposedStartsAt!) + 1);
    }
    if (!Number.isFinite(next)) return;
    const handle = setTimeout(
      () => this.clock.update((tick) => tick + 1),
      Math.min(Math.max(0, next - now), maxTimerDelay),
    );
    onCleanup(() => clearTimeout(handle));
  });
  readonly calendarActionsById = computed<ReadonlyMap<string, CalendarActionMeta>>(() => {
    const result = this.currentPageRequests();
    if (!result) return new Map();
    const now = Date.now();
    const origin = this.ctx.window?.location?.origin ?? '';
    const portalUrl = /^https?:\/\//.test(origin)
      ? `${origin}/marcar/${encodeURIComponent(this.ctx.slug())}/conta`
      : null;
    const clinicName = this.ctx.clinicName();
    const map = new Map<string, CalendarActionMeta>();
    for (const item of this.groupedRequests().upcoming) {
      if (item.status !== 'Accepted') continue;
      const startMs = Date.parse(item.startsAt);
      if (Number.isNaN(startMs) || startMs < now) continue;
      const event: CalendarAppointmentInput = {
        id: item.id,
        clinicName,
        practitionerName: item.practitionerName,
        startsAt: item.startsAt,
        endsAt: item.endsAt ?? null,
        timeZone: result.timeZone ?? null,
        portalUrl,
      };
      map.set(item.id, {
        event,
        googleUrl: buildGoogleCalendarUrl(event),
        accessibleWhen: appointmentRange(item, result.timeZone),
      });
    }
    return map;
  });

  private requestsGeneration = 0;

  constructor(
    private readonly ctx: PortalContext,
    private readonly hooks: PortalRequestsHooks,
  ) {
    ctx.onClear(() => {
      this.requestsGeneration++;
      this.requests.set(null);
      this.loadedPage.set(null);
      this.loadingRequests.set(false);
      this.requestsError.set(false);
      this.requestsStatus.set('');
      this.requestedPage.set(1);
      this.showRequestsPagination.set(false);
      this.proposalActions.set({});
      this.proposalFeedback.set(null);
    });
  }

  proposalBusyAction(id: string): 'accept' | 'decline' | null {
    return this.proposalActions()[id] ?? null;
  }

  selectRequestsPage(page: number): void {
    if (this.loadingRequests()) return;
    this.hooks.closePreIntake(() => {
      this.hooks.focusHeading();
      void this.loadRequests(page);
    });
  }

  refreshRequests(): void {
    if (!this.ctx.session() || this.loadingRequests() || this.ctx.busy()) return;
    this.hooks.focusHeading();
    void this.loadRequests(this.requestedPage(), true);
  }

  downloadCalendarEvent(event: CalendarAppointmentInput): void {
    const ics = buildAppointmentIcs(event);
    if (!ics) {
      this.ctx.error.set('Não foi possível gerar o ficheiro de calendário. Tente novamente.');
      return;
    }
    this.ctx.error.set('');
    try {
      downloadIcsFile(calendarEventFilename(event.id), ics);
    } catch {
      this.ctx.error.set('Não foi possível descarregar o ficheiro de calendário. Tente novamente.');
    }
  }

  async respondToProposal(item: PortalRequestItem, action: 'accept' | 'decline'): Promise<void> {
    const token = this.ctx.session();
    if (!token || !this.canRespondToProposal(item)) return;
    const slug = this.ctx.slug();
    const generation = this.ctx.generation;
    this.hooks.focusHeading();
    this.setProposalAction(item.id, action);
    this.proposalFeedback.set(null);
    this.ctx.error.set('');
    try {
      const updated = await firstValueFrom(
        this.ctx.http
          .post<PortalRequestItem | null>(
            `${this.ctx.endpoint()}/requests/${encodeURIComponent(item.id)}/proposal/${action}`,
            { proposalVersion: item.proposalVersion },
            {
              headers: { 'X-CSRF-TOKEN': token },
              context: this.ctx.anonymousContext(),
            },
          )
          .pipe(takeUntilDestroyed(this.ctx.destroy)),
      );
      if (!this.ctx.isCurrentSession(generation, slug)) return;
      this.setProposalAction(item.id, null);
      await this.loadRequests(this.requestedPage(), false, true);
      if (!this.ctx.isCurrentSession(generation, slug)) return;
      this.hooks.focusHeading();
      const refreshed = this.requestsError()
        ? null
        : (this.currentPageRequests()?.items.find((entry) => entry.id === item.id) ?? null);
      this.reportProposalOutcome(item, action, updated?.status ?? null, refreshed?.status ?? null);
    } catch (error) {
      await this.reportProposalError(item, error, generation, slug);
    }
  }

  private canRespondToProposal(item: PortalRequestItem): boolean {
    return (
      !this.ctx.busy() &&
      !this.loadingRequests() &&
      !this.proposalActions()[item.id] &&
      item.proposalVersion != null
    );
  }

  private async reportProposalError(
    item: PortalRequestItem,
    error: unknown,
    generation: number,
    slug: string,
  ): Promise<void> {
    if (!this.ctx.isCurrentSession(generation, slug)) return;
    this.setProposalAction(item.id, null);
    const status = error instanceof HttpErrorResponse ? error.status : null;
    if (status === 401) {
      this.ctx.expireSession();
      return;
    }
    if (status === 409) {
      const rebookParams = this.buildRebookQueryParams(item);
      await this.loadRequests(this.requestedPage(), false, true);
      if (!this.ctx.isCurrentSession(generation, slug)) return;
      this.hooks.focusHeading();
      this.proposalFeedback.set({
        tone: 'warning',
        message:
          'Esta proposta já não está disponível ou o horário foi ocupado. Atualizámos o estado do pedido.',
        rebookParams,
      });
      return;
    }
    this.proposalFeedback.set({
      tone: 'danger',
      message:
        status === 429
          ? 'Fez vários pedidos. Aguarde um minuto e volte a tentar.'
          : 'Não foi possível concluir a ação. Tente novamente.',
    });
  }

  private reportProposalOutcome(
    item: PortalRequestItem,
    action: 'accept' | 'decline',
    returnedStatus: PortalRequestItem['status'] | null,
    refreshedStatus: PortalRequestItem['status'] | null,
  ): void {
    const effectiveStatus = refreshedStatus ?? returnedStatus;
    const updatedState = () => {
      this.proposalFeedback.set({
        tone: 'info',
        message: 'Resposta registada. Consulte o estado atual do pedido na lista.',
      });
      this.requestsStatus.set('Estado do pedido atualizado.');
    };
    if (action === 'accept') {
      if (returnedStatus === 'Accepted' && refreshedStatus === 'Accepted') {
        this.proposalFeedback.set({
          tone: 'success',
          message: 'Horário aceite. A sua marcação ficou confirmada.',
        });
        this.requestsStatus.set('Horário aceite.');
      } else if (effectiveStatus === 'Cancelled') {
        this.proposalFeedback.set({
          tone: 'info',
          message: 'O pedido foi cancelado. Atualizámos o estado do pedido.',
          rebookParams: this.buildRebookQueryParams(item),
        });
        this.requestsStatus.set('Pedido cancelado.');
      } else if (effectiveStatus === 'Expired') {
        this.proposalFeedback.set({
          tone: 'warning',
          message: 'Esta proposta expirou. Atualizámos o estado do pedido.',
          rebookParams: this.buildRebookQueryParams(item),
        });
        this.requestsStatus.set('Proposta expirada.');
      } else {
        updatedState();
      }
    } else if (effectiveStatus === 'Cancelled' || effectiveStatus === 'Expired') {
      this.proposalFeedback.set({
        tone: 'info',
        message: 'Proposta recusada.',
        rebookParams: this.buildRebookQueryParams(item),
      });
      this.requestsStatus.set('Proposta recusada.');
    } else if (effectiveStatus === 'Accepted') {
      this.proposalFeedback.set({
        tone: 'info',
        message: 'O pedido já se encontra aceite. Atualizámos o estado do pedido.',
      });
      this.requestsStatus.set('Estado do pedido atualizado.');
    } else {
      updatedState();
    }
  }

  async loadRequests(page: number, announce = false, force = false): Promise<void> {
    const ctx = this.ctx;
    if (!ctx.session() || (!force && this.loadingRequests())) return;
    const slug = ctx.slug();
    const generation = ctx.generation;
    const reqGen = ++this.requestsGeneration;
    this.beginRequestsLoad(page);
    const isCurrent = () =>
      ctx.isCurrentSession(generation, slug) && reqGen === this.requestsGeneration;
    try {
      const result = await firstValueFrom(
        ctx.http
          .get<PortalRequests>(ctx.endpoint() + '/requests', {
            params: { page },
            context: ctx.anonymousContext(),
          })
          .pipe(takeUntilDestroyed(ctx.destroy)),
      );
      if (!isCurrent()) return;
      this.requests.set(result);
      this.loadedPage.set(page);
      this.showRequestsPagination.set(page > 1 || result.hasMore);
      this.requestsStatus.set(announce ? 'Pedidos atualizados.' : '');
    } catch (error) {
      if (!isCurrent()) return;
      this.reportRequestsLoadError(error);
    } finally {
      if (isCurrent()) this.loadingRequests.set(false);
    }
  }

  private beginRequestsLoad(page: number): void {
    const keepingCurrentPage = this.loadedPage() === page && this.requests() !== null;
    if (!keepingCurrentPage) {
      this.requests.set(null);
      this.loadedPage.set(null);
    }
    this.requestedPage.set(page);
    this.loadingRequests.set(true);
    this.requestsError.set(false);
    const status = keepingCurrentPage
      ? 'A atualizar os pedidos…'
      : this.showRequestsPagination()
        ? `A carregar página ${page}…`
        : 'A carregar os pedidos…';
    this.requestsStatus.set(status);
  }

  private reportRequestsLoadError(error: unknown): void {
    this.requestsStatus.set('');
    if (error instanceof HttpErrorResponse && error.status === 401) {
      this.ctx.expireSession();
    } else {
      this.requestsError.set(true);
    }
  }

  /** Keeps the list in step after the pre-intake is saved or revoked. */
  updatePreIntakeStatus(appointmentId: string, status: 'None' | 'Submitted' | 'Revoked'): void {
    this.requests.update((r) => {
      if (!r) return r;
      return {
        ...r,
        items: r.items.map((i) => (i.id === appointmentId ? { ...i, preIntakeStatus: status } : i)),
      };
    });
  }

  historyRebookQueryParams(item: PortalRequestItem): Record<string, string> | null {
    if (!this.ctx.bookingAvailable() || !rebookableStatuses.has(item.status)) return null;
    const params = this.buildRebookQueryParams(item);
    return this.ctx.publicContext()?.services.some((service) => service.id === params['servico'])
      ? params
      : null;
  }

  private buildRebookQueryParams(item: PortalRequestItem): Record<string, string> {
    const params: Record<string, string> = { conta: '1' };
    const ctx = this.ctx.publicContext();
    const sameSlug = ctx?.slug === this.ctx.slug();
    const serviceId =
      item.serviceId?.trim() ||
      uniqueIdByName(sameSlug && ctx ? ctx.services : [], item.serviceName);
    const practitionerId =
      item.practitionerId?.trim() ||
      uniqueIdByName(sameSlug && ctx ? ctx.practitioners : [], item.practitionerName);
    if (serviceId) params['servico'] = serviceId;
    if (practitionerId) params['profissional'] = practitionerId;
    return params;
  }

  private setProposalAction(id: string, action: 'accept' | 'decline' | null): void {
    this.proposalActions.update((current) => {
      const next = { ...current };
      if (action) next[id] = action;
      else delete next[id];
      return next;
    });
  }
}
