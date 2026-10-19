import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { Practitioner } from '../../core/models';
import { errorMessage } from '../../core/errors';
import { AvailabilityEditor } from './availability-editor';

@Component({
  selector: 'gf-schedules',
  imports: [AvailabilityEditor],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <header>
      <span class="eyebrow">GESTÃO DO GABINETE</span>
      <h1>Horários</h1>
      <p>
        Disponibilidade, intervalos e ausências em {{ session.user()?.clinicName }}. Para gerir
        outro gabinete, troque de estabelecimento.
      </p>
    </header>
    @if (error()) {
      <p class="error" role="alert">{{ error() }}</p>
    }
    @if (loading()) {
      <p role="status">A carregar funcionários…</p>
    }
    <section class="panel">
      <h2>Escolher funcionário</h2>
      @for (person of practitioners(); track person.id) {
        <button
          type="button"
          class="secondary"
          [attr.aria-pressed]="selected()?.id === person.id"
          (click)="selected.set(person)"
        >
          {{ person.name }}
        </button>
      } @empty {
        @if (!loading()) {
          <p>
            Ainda não existem perfis de agenda neste gabinete. Crie um funcionário ou atribua-lhe
            acesso a este gabinete.
          </p>
        }
      }
    </section>
    @if (selected(); as person) {
      <section class="panel">
        <gf-availability-editor [practitioner]="person" (closed)="selected.set(null)" />
      </section>
    }
  `,
  styles: `
    :host {
      display: block;
      max-width: 1200px;
      margin: auto;
    }
    header {
      margin-bottom: 1.5rem;
    }
    .panel {
      padding: 1.5rem;
      margin-top: 1rem;
    }
    button {
      margin: 0.4rem;
    }
    .panel h2 {
      margin-top: 0;
    }
  `,
})
export class Schedules {
  protected readonly session = inject(Session);
  protected readonly practitioners = signal<Practitioner[]>([]);
  protected readonly selected = signal<Practitioner | null>(null);
  protected readonly loading = signal(true);
  protected readonly error = signal('');
  constructor() {
    inject(ClinicApi)
      .practitioners()
      .subscribe({
        next: (rows) => {
          this.practitioners.set(rows.filter((p) => p.active));
          this.loading.set(false);
        },
        error: (e) => {
          this.error.set(errorMessage(e));
          this.loading.set(false);
        },
      });
  }
}
