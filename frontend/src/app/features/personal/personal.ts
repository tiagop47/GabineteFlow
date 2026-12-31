import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  DestroyRef,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Session } from '../../core/auth';
import { numericDateLabel, timeZoneLabel, today } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { Availability, AvailabilityApi } from '../availability/availability-api';

@Component({
  selector: 'gf-personal',
  imports: [RouterLink, PageHeader, ...UI_PRIMITIVES],
  templateUrl: './personal.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Personal {
  protected readonly session = inject(Session);
  private readonly availabilityApi = inject(AvailabilityApi);
  private readonly destroyRef = inject(DestroyRef);
  private schedulePractitionerId: string | null = null;
  private readonly mySchedule = viewChild<ElementRef<HTMLElement>>('mySchedule');
  protected readonly communications =
    inject(ActivatedRoute).snapshot.data['communications'] === true;
  protected readonly schedule = signal<Availability | null>(null);
  protected readonly scheduleError = signal('');
  protected readonly scheduleLoading = signal(false);
  protected readonly role = computed(() =>
    this.session.user()?.organizationRole === 'Leader'
      ? 'Líder da organização'
      : this.session.user()?.roles.includes('Admin')
        ? 'Responsável do gabinete'
        : this.session.user()?.roles.includes('Reception')
          ? 'Receção'
          : 'Funcionário',
  );
  protected readonly actions = computed(() =>
    [
      {
        path: '/agenda',
        title: 'Abrir agenda',
        description: 'Consultar a equipa, encontrar clientes e gerir as suas marcações.',
        allowed: this.session.canReadAgenda(),
      },
      {
        path: '/pacientes',
        title: 'Consultar clientes',
        description: 'Abrir contactos e fichas dos clientes da organização.',
        allowed: this.session.can('Patients.Manage'),
      },
      {
        path: '/caixa',
        title: 'Abrir caixa',
        description: 'Consultar recebimentos e movimentos do gabinete.',
        allowed: this.session.can('Finance.Read'),
      },
    ].filter((action) => action.allowed),
  );
  protected readonly management = computed(() =>
    [
      {
        path: '/funcionarios',
        title: 'Funcionários',
        description: 'Criar contas e atribuir acesso aos gabinetes.',
        allowed: this.session.canManageTeam(),
      },
      {
        path: '/gabinetes',
        title: 'Gabinetes',
        description: 'Gerir os espaços de trabalho da organização.',
        allowed: this.session.canManageTeam(),
      },
      {
        path: '/horarios',
        title: 'Horários',
        description: 'Organizar horários habituais e ausências da equipa.',
        allowed: this.session.can('Availability.Manage'),
      },
      {
        path: '/configuracao',
        title: 'Configuração',
        description: 'Editar os dados, serviços e impressão deste gabinete.',
        // The route is administrator-only; a capability card would dead-end other roles.
        allowed: this.session.isAdmin(),
      },
    ].filter((action) => action.allowed),
  );
  protected readonly week = computed(() => {
    const names = [
      'Domingo',
      'Segunda-feira',
      'Terça-feira',
      'Quarta-feira',
      'Quinta-feira',
      'Sexta-feira',
      'Sábado',
    ];
    return [1, 2, 3, 4, 5, 6, 0].map((day) => ({
      name: names[day],
      windows: (this.schedule()?.windows ?? [])
        .filter((window) => window.dayOfWeek === day)
        .sort((a, b) => a.startMinute - b.startMinute),
    }));
  });
  protected readonly absences = computed(() =>
    (this.schedule()?.closedDates ?? [])
      .filter((date) => date >= today(this.session.timeZone()))
      .sort((a, b) => a.localeCompare(b))
      .slice(0, 3)
      .map(numericDateLabel),
  );
  protected readonly timeZoneLabel = timeZoneLabel;
  protected minute(value: number): string {
    return `${String(Math.floor(value / 60)).padStart(2, '0')}:${String(value % 60).padStart(2, '0')}`;
  }
  constructor() {
    const id = this.session.user()?.practitionerId;
    if (
      !this.communications &&
      id &&
      !this.session.user()?.staffProfileRequired &&
      (this.session.can('Availability.ReadOwn') || this.session.can('Availability.Manage'))
    ) {
      this.schedulePractitionerId = id;
      this.loadSchedule(id);
    }
  }

  protected retrySchedule(): void {
    const id = this.schedulePractitionerId;
    if (!id || this.scheduleLoading()) return;
    this.loadSchedule(id);
  }

  private loadSchedule(id: string): void {
    // The retry button unmounts with the alert, so a recovered read moves focus
    // to the section it was trying to reach.
    const recovering = this.scheduleError() !== '';
    this.scheduleLoading.set(true);
    this.scheduleError.set('');
    this.availabilityApi
      .get(id)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (schedule) => {
          this.schedule.set(schedule);
          this.scheduleLoading.set(false);
          if (recovering) {
            setTimeout(() => this.mySchedule()?.nativeElement.focus());
          }
        },
        error: (error) => {
          this.scheduleError.set(errorMessage(error));
          this.scheduleLoading.set(false);
        },
      });
  }
}
