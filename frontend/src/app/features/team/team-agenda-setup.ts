import {
  ChangeDetectionStrategy,
  Component,
  effect,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { TeamApi, TeamMember } from '../../core/team-api';
import { Practitioner } from '../../core/models';
import { errorMessage } from '../../core/errors';
import { AvailabilityEditor } from '../availability/availability-editor';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';

@Component({
  selector: 'gf-team-agenda-setup',
  imports: [RouterLink, AvailabilityEditor, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (member().active) {
      <section class="my-4 space-y-3" aria-label="Agenda e horários do funcionário">
        @if (profile(); as person) {
          <h3 class="text-base font-semibold">Agenda de {{ person.name }}</h3>
          <p class="text-sm text-muted">
            Conta e agenda associadas em {{ session.user()?.clinicName }}. O horário orienta a
            disponibilidade; as marcações manuais permitem horas extra.
          </p>
          <div class="flex flex-wrap gap-2">
            <button gfButton (click)="editing.set(!editing())">
              Configurar horário e ausências
            </button>
            <a gfButton routerLink="/agenda">Ver agenda e criar marcação</a>
          </div>
          @if (editing()) {
            <gf-availability-editor
              [practitioner]="person"
              (saved)="saved.set(true)"
              (closed)="editing.set(false)"
            />
          }
          @if (saved()) {
            <gf-alert tone="success">Horário guardado. A agenda já pode ser utilizada.</gf-alert>
          }
        } @else if (loading()) {
          <p class="text-sm text-muted" role="status">A verificar a ligação à agenda…</p>
        } @else if (ownLeader()) {
          <p class="text-sm text-muted">
            Se também atende clientes, ative a sua agenda neste gabinete. Mantém a liderança da
            organização.
          </p>
          <button gfButton [disabled]="busy()" (click)="activateLeader()">
            Ativar a minha agenda
          </button>
        }
        @if (error()) {
          <gf-alert tone="danger">{{ error() }}</gf-alert>
        }
      </section>
    }
  `,
})
export class TeamAgendaSetup {
  readonly member = input.required<TeamMember>();
  readonly changed = output<TeamMember>();
  protected readonly session = inject(Session);
  private readonly api = inject(ClinicApi);
  private readonly team = inject(TeamApi);
  protected readonly profile = signal<Practitioner | null>(null);
  protected readonly loading = signal(false);
  protected readonly busy = signal(false);
  private readonly availabilityEditor = viewChild(AvailabilityEditor);

  hasUnsavedChanges(): boolean {
    return this.availabilityEditor()?.hasUnsavedChanges() ?? false;
  }

  protected readonly editing = signal(false);
  protected readonly saved = signal(false);
  protected readonly error = signal('');
  constructor() {
    effect((onCleanup) => {
      const member = this.member();
      const assignment = member.assignments.find(
        (a) => a.establishmentId === this.session.user()?.clinicId && a.active,
      );
      this.profile.set(null);
      this.saved.set(false);
      this.editing.set(false);
      this.error.set('');
      this.loading.set(false);
      if (!member.active || !assignment?.practitionerId) return;
      this.loading.set(true);
      const subscription = this.api.practitioners().subscribe({
        next: (rows) => {
          this.profile.set(
            rows.find((p) => p.id === assignment.practitionerId && p.active) ?? null,
          );
          this.loading.set(false);
          if (!this.profile())
            this.error.set('O perfil associado não está ativo. Reveja a atribuição ao gabinete.');
        },
        error: (e) => {
          this.loading.set(false);
          this.error.set(errorMessage(e));
        },
      });
      onCleanup(() => subscription.unsubscribe());
    });
  }
  protected ownLeader(): boolean {
    return (
      this.member().userId === this.session.user()?.id &&
      this.session.user()?.organizationRole === 'Leader'
    );
  }
  protected async activateLeader(): Promise<void> {
    const clinic = this.session.user()?.clinicId;
    if (this.busy() || !clinic || !this.ownLeader() || !this.member().active) return;
    this.busy.set(true);
    this.error.set('');
    try {
      this.changed.emit(
        await firstValueFrom(this.team.assign(this.member(), clinic, 'Practitioner')),
      );
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}
