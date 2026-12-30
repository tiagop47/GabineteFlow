import { DOCUMENT } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { Appointment } from '../../core/models';
import { dayRange, localDate } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { Icon } from '../../shared/icon';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { appointmentConfirmationUrl, buildWhatsAppConfirmationUrl } from './whatsapp-link';

/** A colleague may receive a client without gaining access to clinical or financial management. */
@Component({
  selector: 'gf-reception-actions',
  imports: [Icon, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="mt-2 flex flex-wrap items-center gap-2">
      @if (appointment().patientPhone; as phone) {
        <a class="text-sm font-medium text-brand-700 underline" [href]="'tel:' + phone">{{
          phone
        }}</a>
      }
      @if (whatsappUrl(); as url) {
        <a gfButton variant="quiet" [href]="url" target="_blank" rel="noopener noreferrer">
          <gf-icon name="message" /> WhatsApp
          <span class="sr-only">
            — confirmar marcação de {{ appointment().patientName }} (abre numa nova janela)</span
          >
        </a>
      }
      @if (appointment().status === 'Scheduled' || appointment().status === 'Confirmed') {
        @if (appointment().attendance === 'Arrived') {
          <gf-badge tone="info">Na receção · Chegou</gf-badge>
        } @else if (appointment().attendance === 'InService') {
          <gf-badge tone="success">Em atendimento</gf-badge>
        } @else if (!appointment().pendingApproval && canReceive()) {
          <button
            gfButton
            variant="primary"
            [disabled]="busy() || !!refreshState()"
            (click)="arrive()"
          >
            {{ busy() ? 'A registar…' : 'Registar chegada' }}
          </button>
        }
      }
    </div>
    @if (notice()) {
      <gf-alert tone="info" class="mt-2">{{ notice() }}</gf-alert>
    }
    @if (error()) {
      <gf-alert tone="danger" class="mt-2">{{ error() }}</gf-alert>
    }
    @if (refreshState() === 'retry') {
      <button
        gfButton
        variant="secondary"
        class="mt-2"
        [disabled]="busy()"
        (click)="retryRefresh()"
      >
        {{ busy() ? 'A atualizar…' : 'Atualizar marcação' }}
      </button>
    }
  `,
})
export class ReceptionActions {
  readonly appointment = input.required<Appointment>();
  readonly changed = output<Appointment>();
  private readonly document = inject(DOCUMENT);
  private readonly api = inject(ClinicApi);
  private readonly session = inject(Session);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly refreshState = signal<'retry' | 'missing' | null>(null);
  protected canReceive(): boolean {
    return this.session.can('Agenda.ReadBoard') || this.session.can('Agenda.ReadTeam');
  }

  protected whatsappUrl(): string | null {
    const appointment = this.appointment();
    if (appointment.pendingApproval) return null;
    if (['Cancelled', 'Completed', 'NoShow'].includes(appointment.status)) return null;
    if (appointment.attendance === 'Arrived' || appointment.attendance === 'InService') return null;
    const startsAt = Date.parse(appointment.startsAt);
    const endsAt = appointment.endsAt ? Date.parse(appointment.endsAt) : Number.NaN;
    if (Number.isNaN(startsAt) || startsAt <= Date.now()) return null;
    if (!Number.isNaN(endsAt) && endsAt <= Date.now()) return null;
    return buildWhatsAppConfirmationUrl({
      phone: appointment.patientPhone,
      patientName: appointment.patientName,
      startsAt: appointment.startsAt,
      timeZone: this.session.timeZone(),
      clinicName: this.session.user()?.clinicName,
      confirmationUrl: appointmentConfirmationUrl(this.document, appointment.confirmationToken),
      kind: 'appointment',
    });
  }
  protected async arrive(): Promise<void> {
    const original = this.appointment();
    if (
      this.busy() ||
      this.refreshState() ||
      !this.canReceive() ||
      original.pendingApproval ||
      !['Scheduled', 'Confirmed'].includes(original.status) ||
      (original.attendance && original.attendance !== 'Expected')
    )
      return;
    this.busy.set(true);
    this.error.set('');
    this.notice.set('');
    try {
      const updated = await firstValueFrom(this.api.arrival(original));
      this.changed.emit({
        ...original,
        ...updated,
        patientPhone: updated.patientPhone ?? original.patientPhone,
      });
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 412) {
        this.refreshState.set('retry');
        await this.refreshAppointment(original);
      } else {
        this.error.set(errorMessage(error));
      }
    } finally {
      this.busy.set(false);
    }
  }

  protected async retryRefresh(): Promise<void> {
    if (this.busy() || this.refreshState() !== 'retry' || !this.canReceive()) return;
    this.busy.set(true);
    try {
      await this.refreshAppointment(this.appointment());
    } finally {
      this.busy.set(false);
    }
  }

  private async refreshAppointment(original: Appointment): Promise<void> {
    const zone = this.session.timeZone();
    const range = dayRange(localDate(original.startsAt, zone), 1, zone);
    try {
      const board = await firstValueFrom(this.api.teamAgenda(range.from, range.to));
      if (this.destroyRef.destroyed || this.appointment().id !== original.id) return;
      const current = board.appointments.find((appointment) => appointment.id === original.id);
      if (!current) {
        this.refreshState.set('missing');
        this.error.set(
          'A marcação já não aparece neste dia. Feche os detalhes e consulte a agenda.',
        );
        return;
      }
      this.error.set('');
      this.notice.set(
        current.attendance === 'Arrived' || current.attendance === 'InService'
          ? 'Chegada já registada.'
          : 'A marcação foi atualizada. Confira os dados antes de continuar.',
      );
      this.refreshState.set(null);
      this.changed.emit(current);
    } catch (error) {
      if (!this.destroyRef.destroyed) this.error.set(errorMessage(error));
    }
  }
}
