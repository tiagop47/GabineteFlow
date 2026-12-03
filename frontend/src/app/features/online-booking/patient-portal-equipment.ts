import { DecimalPipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, input, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { Icon } from '../../shared/icon';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import type { PatientPortalEquipmentItem } from './online-booking-api';
import type { PortalContext } from './patient-portal-context';
import { equipmentDemand, equipmentDemandTone } from './patient-portal-helpers';

/** The clinic's machines with their usage, so the client can pick a quieter one. */
export class PortalEquipmentState {
  readonly equipment = signal<PatientPortalEquipmentItem[]>([]);
  readonly equipmentError = signal(false);
  readonly equipmentLoading = signal(false);
  readonly selectedEquipmentServices = signal<Partial<Record<string, string>>>({});
  readonly failedEquipmentImages = signal<ReadonlySet<string>>(new Set());

  constructor(private readonly ctx: PortalContext) {
    ctx.onClear(() => {
      this.equipment.set([]);
      this.equipmentError.set(false);
      this.equipmentLoading.set(false);
      this.selectedEquipmentServices.set({});
      this.failedEquipmentImages.set(new Set());
    });
  }

  markEquipmentImageFailed(equipmentId: string): void {
    this.failedEquipmentImages.update((failed) => {
      if (failed.has(equipmentId)) return failed;
      const next = new Set(failed);
      next.add(equipmentId);
      return next;
    });
  }

  selectEquipmentService(equipmentId: string, serviceId: string): void {
    this.selectedEquipmentServices.update((selected) => ({
      ...selected,
      [equipmentId]: serviceId,
    }));
  }

  async loadEquipment(): Promise<void> {
    const ctx = this.ctx;
    if (!ctx.session() || this.equipmentLoading()) return;
    const slug = ctx.slug();
    const generation = ctx.generation;
    this.equipmentLoading.set(true);
    this.equipmentError.set(false);
    this.failedEquipmentImages.set(new Set());
    try {
      const result = await firstValueFrom(
        ctx.api.portalEquipment(slug).pipe(takeUntilDestroyed(ctx.destroy)),
      );
      if (ctx.isCurrentSession(generation, slug)) this.equipment.set(result.items);
    } catch (error) {
      if (!ctx.isCurrentSession(generation, slug)) return;
      const status = error instanceof HttpErrorResponse ? error.status : null;
      if (status === 401) {
        ctx.expireSession();
      } else if (status !== 403 && status !== 404) {
        this.equipmentError.set(true);
      }
    } finally {
      if (ctx.isCurrentSession(generation, slug)) this.equipmentLoading.set(false);
    }
  }
}

@Component({
  // Attribute selector: the card's own <section> is the host, so it stays a direct child of <main>.
  // eslint-disable-next-line @angular-eslint/component-selector
  selector: 'section[gfPortalEquipment]',
  imports: [DecimalPipe, RouterLink, Icon, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @let state = equipment();
    <h2 id="portal-equipment-title" class="m-0 text-xl font-semibold tracking-tight">
      Equipamentos do gabinete
    </h2>
    @if (state.equipmentLoading()) {
      <p class="sr-only" role="status">A carregar equipamentos…</p>
      <div class="grid grid-cols-1 gap-4 md:grid-cols-2" aria-hidden="true">
        <gf-skeleton shape="block" />
        <gf-skeleton shape="block" />
      </div>
    } @else if (state.equipmentError()) {
      <gf-alert tone="warning">
        <div class="flex flex-wrap items-center justify-between gap-3">
          <p class="m-0">Não foi possível carregar os equipamentos do gabinete.</p>
          <button gfButton variant="secondary" type="button" (click)="state.loadEquipment()">
            Tentar novamente
          </button>
        </div>
      </gf-alert>
    } @else {
      <div class="grid grid-cols-1 gap-4 md:grid-cols-2">
        @for (machine of state.equipment(); track machine.id) {
          <article class="flex min-w-0 flex-col gap-4 rounded-lg border border-line bg-canvas p-4">
            @if (machine.imageUrl && !state.failedEquipmentImages().has(machine.id)) {
              <img
                [src]="machine.imageUrl"
                alt=""
                loading="lazy"
                (error)="state.markEquipmentImageFailed(machine.id)"
                class="aspect-video w-full rounded-lg object-cover"
              />
            } @else {
              <div class="grid aspect-video place-items-center rounded-lg bg-subtle text-muted">
                <gf-icon name="sparkles" class="size-8" />
              </div>
            }
            <div class="flex flex-wrap items-start justify-between gap-2">
              <h3 class="m-0 text-lg font-semibold wrap-anywhere">
                {{ machine.name }}
              </h3>
              <gf-badge [tone]="machine.inMaintenance ? 'warning' : 'success'">
                {{ machine.inMaintenance ? 'Em manutenção' : 'Disponível' }}
              </gf-badge>
            </div>
            @if (machine.publicDescription; as description) {
              <p class="m-0 text-sm wrap-anywhere text-muted">{{ description }}</p>
            }
            <div class="flex flex-col items-start gap-2">
              <div class="flex w-full flex-wrap items-baseline justify-between gap-2">
                <span class="text-sm text-muted">
                  Taxa de utilização · {{ machine.periodLabel }}
                </span>
                @if (!machine.inMaintenance && machine.utilizationPercent !== null) {
                  <span class="font-semibold tabular-nums">
                    {{ machine.utilizationPercent | number: '1.0-1' }} %
                  </span>
                }
              </div>
              @if (!machine.inMaintenance && machine.utilizationPercent !== null) {
                <div
                  class="h-2 w-full overflow-hidden rounded-full bg-subtle"
                  role="progressbar"
                  aria-valuemin="0"
                  aria-valuemax="100"
                  [attr.aria-valuenow]="machine.utilizationPercent"
                  [attr.aria-label]="'Taxa de utilização de ' + machine.name"
                >
                  <div
                    class="h-full rounded-full bg-brand-700"
                    [style.width.%]="machine.utilizationPercent"
                  ></div>
                </div>
                @if (equipmentDemand[machine.demandLevel]; as demand) {
                  <gf-badge [tone]="equipmentDemandTone[machine.demandLevel]">
                    {{ demand }}
                  </gf-badge>
                }
              } @else {
                <p class="m-0 text-sm text-muted">
                  {{
                    machine.inMaintenance ? 'Temporariamente indisponível' : 'Sem dados suficientes'
                  }}
                </p>
              }
            </div>
            @let serviceId =
              state.selectedEquipmentServices()[machine.id] ?? machine.services[0]?.id;
            @if (machine.services.length === 1) {
              @let service = machine.services[0];
              <gf-badge class="self-start">
                {{ service.name }} · {{ service.durationMinutes }} min
              </gf-badge>
            } @else if (machine.services.length > 1) {
              <div class="flex flex-wrap gap-2" role="group" aria-label="Serviços associados">
                @for (service of machine.services; track service.id) {
                  <button
                    gfButton
                    type="button"
                    variant="secondary"
                    class="max-w-full min-w-0 rounded-full! text-left wrap-anywhere aria-pressed:border-brand-700 aria-pressed:bg-brand-50"
                    [attr.aria-pressed]="serviceId === service.id"
                    (click)="state.selectEquipmentService(machine.id, service.id)"
                  >
                    {{ service.name }} · {{ service.durationMinutes }} min
                  </button>
                }
              </div>
            }
            @if (ctx().bookingAvailable() && serviceId && !machine.inMaintenance) {
              <div class="mt-auto">
                <a
                  gfButton
                  variant="secondary"
                  [routerLink]="['/marcar', ctx().slug()]"
                  [queryParams]="{ conta: '1', servico: serviceId }"
                  >Marcar com esta máquina</a
                >
              </div>
            }
          </article>
        }
      </div>
    }
  `,
})
export class PatientPortalEquipment {
  readonly ctx = input.required<PortalContext>();
  readonly equipment = input.required<PortalEquipmentState>();
  protected readonly equipmentDemand = equipmentDemand;
  protected readonly equipmentDemandTone = equipmentDemandTone;
}
