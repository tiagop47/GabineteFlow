import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { Appointment } from '../../core/models';
import { errorMessage } from '../../core/errors';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';

/** A colleague may receive a client without gaining access to clinical or financial management. */
@Component({
  selector: 'gf-reception-actions',
  imports: [...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (appointment().patientPhone; as phone) {
      <a class="block text-sm text-brand-700 underline" [href]="'tel:' + phone">{{ phone }}</a>
    }
    @if (appointment().status === 'Scheduled' || appointment().status === 'Confirmed') {
      @if (appointment().attendance === 'Arrived') {
        <gf-badge tone="info">Na receção · Chegou</gf-badge>
      } @else if (appointment().attendance === 'InService') {
        <gf-badge tone="success">Em atendimento</gf-badge>
      } @else if (!appointment().pendingApproval && canReceive()) {
        <button gfButton class="mt-2" [disabled]="busy()" (click)="arrive()">
          {{ busy() ? 'A registar…' : 'Registar chegada' }}
        </button>
      }
    }
    @if (error()) {
      <gf-alert tone="danger">{{ error() }}</gf-alert>
    }
  `,
})
export class ReceptionActions {
  readonly appointment = input.required<Appointment>();
  readonly changed = output<Appointment>();
  private readonly api = inject(ClinicApi);
  private readonly session = inject(Session);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected canReceive(): boolean {
    return this.session.can('Agenda.ReadBoard') || this.session.can('Agenda.ReadTeam');
  }
  protected async arrive(): Promise<void> {
    const original = this.appointment();
    if (
      this.busy() ||
      !this.canReceive() ||
      original.pendingApproval ||
      !['Scheduled', 'Confirmed'].includes(original.status) ||
      (original.attendance && original.attendance !== 'Expected')
    )
      return;
    this.busy.set(true);
    this.error.set('');
    try {
      const updated = await firstValueFrom(this.api.arrival(original));
      this.changed.emit({
        ...original,
        ...updated,
        patientPhone: updated.patientPhone ?? original.patientPhone,
      });
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
