import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, input, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { dateLabel, localDate } from '../../core/clinic-time';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import type { PortalSessionPack } from './online-booking-api';
import type { PortalContext } from './patient-portal-context';
import type { PortalRequestsState } from './patient-portal-requests';
import { capitalizeLabel } from './public-chrome';

/** Session packs bought by the client; failures never block the requests list. */
export class PortalPacksState {
  readonly packs = signal<PortalSessionPack[]>([]);
  readonly packsError = signal(false);
  readonly packsLoading = signal(false);

  constructor(
    private readonly ctx: PortalContext,
    private readonly requests: PortalRequestsState,
  ) {
    ctx.onClear(() => {
      this.packs.set([]);
      this.packsError.set(false);
      this.packsLoading.set(false);
    });
  }

  retryPacks(): void {
    if (!this.ctx.session() || this.packsLoading()) return;
    void this.loadPacks();
  }

  async loadPacks(): Promise<void> {
    const ctx = this.ctx;
    if (!ctx.session()) return;
    const slug = ctx.slug();
    const generation = ctx.generation;
    this.packsLoading.set(true);
    this.packsError.set(false);
    try {
      const result = await firstValueFrom(
        ctx.api.portalPacks(slug).pipe(takeUntilDestroyed(ctx.destroy)),
      );
      if (!ctx.isCurrentSession(generation, slug)) return;
      this.packs.set(result);
    } catch (error) {
      if (!ctx.isCurrentSession(generation, slug)) return;
      if (error instanceof HttpErrorResponse && error.status === 401) {
        ctx.expireSession();
      } else {
        this.packs.set([]);
        this.packsError.set(true);
      }
    } finally {
      if (ctx.isCurrentSession(generation, slug)) this.packsLoading.set(false);
    }
  }

  packExpiryLabel(pack: PortalSessionPack): string | null {
    if (!pack.expiresAt) return null;
    const zone = this.portalTimeZone();
    if (!zone) return null;
    try {
      return `Válido até ${capitalizeLabel(dateLabel(localDate(pack.expiresAt, zone)))}`;
    } catch {
      return null;
    }
  }

  private portalTimeZone(): string | null {
    const result = this.requests.currentPageRequests();
    if (result?.timeZone) return result.timeZone;
    const ctx = this.ctx.publicContext();
    return ctx && ctx.slug === this.ctx.slug() && ctx.timeZone ? ctx.timeZone : null;
  }
}

@Component({
  // Attribute selector: the card's own <section> is the host, so it stays a direct child of <main>.
  // eslint-disable-next-line @angular-eslint/component-selector
  selector: 'section[gfPortalPacks]',
  imports: [RouterLink, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @let state = packs();
    <h2 id="portal-packs-title" class="m-0 text-lg font-semibold">Os meus packs de sessões</h2>
    @if (state.packsLoading()) {
      <p class="sr-only" role="status">A carregar os packs de sessões…</p>
      <div class="flex flex-col gap-2">
        <gf-skeleton width="half" />
        <gf-skeleton width="quarter" />
        <gf-skeleton width="half" />
      </div>
    } @else if (state.packsError()) {
      <gf-alert tone="warning">
        <div class="flex flex-wrap items-center justify-between gap-3">
          <p class="m-0">
            Não foi possível carregar os seus packs de sessões. Os pedidos e a pré-ficha continuam
            disponíveis.
          </p>
          <button
            gfButton
            variant="secondary"
            type="button"
            [disabled]="state.packsLoading()"
            (click)="state.retryPacks()"
          >
            Tentar novamente
          </button>
        </div>
      </gf-alert>
    } @else {
      <ul class="m-0 flex list-none flex-col gap-4 p-0">
        @for (pack of state.packs(); track pack.id) {
          <li
            class="flex flex-col gap-3 border-t border-line pt-4 first:border-t-0 first:pt-0 sm:flex-row sm:items-center sm:justify-between"
          >
            <div class="min-w-0">
              <div class="flex flex-wrap items-center gap-2">
                <p class="m-0 font-semibold wrap-anywhere">{{ pack.packName }}</p>
                @if (pack.expiringSoon) {
                  <gf-badge tone="warning">Expira em breve</gf-badge>
                }
              </div>
              @if (pack.serviceName; as serviceName) {
                <p class="m-0 mt-1 text-sm wrap-anywhere text-muted">
                  {{ serviceName }}
                </p>
              }
              <p class="m-0 mt-1 text-sm tabular-nums">
                @if (pack.remainingSessions === 1) {
                  1 de {{ pack.totalSessions }} sessões disponível
                } @else {
                  {{ pack.remainingSessions }} de {{ pack.totalSessions }} sessões disponíveis
                }
              </p>
              <div
                class="mt-2 h-2 w-full overflow-hidden rounded-full bg-subtle"
                role="progressbar"
                aria-valuemin="0"
                [attr.aria-valuenow]="pack.remainingSessions"
                [attr.aria-valuemax]="pack.totalSessions"
                [attr.aria-label]="'Sessões disponíveis no pack ' + pack.packName"
              >
                <div
                  class="h-full rounded-full"
                  [class.bg-warning]="pack.expiringSoon"
                  [class.bg-brand-700]="!pack.expiringSoon"
                  [style.width.%]="(100 * pack.remainingSessions) / pack.totalSessions"
                ></div>
              </div>
              @if (state.packExpiryLabel(pack); as expiry) {
                <p class="m-0 mt-1 text-sm text-muted">{{ expiry }}</p>
              }
            </div>
            @if (ctx().bookingAvailable()) {
              <a
                gfButton
                variant="secondary"
                class="shrink-0 self-start"
                [routerLink]="['/marcar', ctx().slug()]"
                [queryParams]="{ conta: '1', servico: pack.serviceId }"
                >Marcar próxima sessão</a
              >
            }
          </li>
        }
      </ul>
    }
  `,
})
export class PatientPortalPacks {
  readonly ctx = input.required<PortalContext>();
  readonly packs = input.required<PortalPacksState>();
}
