import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  inject,
  Injector,
  signal,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { Practitioner } from '../../core/models';
import { errorMessage } from '../../core/errors';
import { Dialog } from '../../shared/dialog';
import { PageHeader } from '../../shared/ui/page-header';
import { UiAlert, UiButton, UiCard, UiEmptyState, UiSkeleton } from '../../shared/ui/primitives';
import { AvailabilityEditor } from './availability-editor';

@Component({
  selector: 'gf-schedules',
  imports: [
    UiCard,
    AvailabilityEditor,
    Dialog,
    PageHeader,
    RouterLink,
    UiAlert,
    UiButton,
    UiEmptyState,
    UiSkeleton,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <gf-page-header
      title="Horários"
      [description]="
        'Disponibilidade, intervalos e ausências em ' +
        (session.user()?.clinicName ?? '') +
        '. Para gerir outro gabinete, troque de estabelecimento.'
      "
    />
    @if (error()) {
      <gf-alert tone="danger">{{ error() }}</gf-alert>
      <button gfButton type="button" (click)="load()">Tentar novamente</button>
    }
    <section
      gfCard
      class="p-6 print:m-0! print:border-none! print:bg-transparent! print:p-0! print:shadow-none! compact:p-4.5"
    >
      <h2>Escolher funcionário</h2>
      @if (loading()) {
        <p class="sr-only" role="status">A carregar funcionários.</p>
        <div class="p-8.75 text-center text-sm text-muted" data-testid="schedules-loading">
          <gf-skeleton width="quarter" />
          <gf-skeleton width="quarter" />
          <gf-skeleton width="quarter" />
        </div>
      }
      @for (person of practitioners(); track person.id) {
        <button
          type="button"
          gfButton
          variant="secondary"
          [attr.aria-pressed]="selected()?.id === person.id"
          (click)="choose(person)"
        >
          {{ person.name }}
        </button>
      } @empty {
        @if (!loading() && !error()) {
          <gf-empty-state
            title="Sem perfis de agenda"
            [description]="
              session.canManageTeam()
                ? 'Ainda não existem perfis de agenda neste gabinete. Crie um funcionário ou atribua-lhe acesso a este gabinete.'
                : 'Ainda não existem perfis de agenda neste gabinete. Peça ao responsável da equipa para criar um funcionário ou atribuir-lhe acesso a este gabinete.'
            "
          >
            @if (session.canManageTeam()) {
              <a gfButton variant="primary" routerLink="/funcionarios" class="mt-4">
                Gerir funcionários
              </a>
            }
          </gf-empty-state>
        }
      }
    </section>
    @if (selected(); as person) {
      <section
        gfCard
        class="p-6 print:m-0! print:border-none! print:bg-transparent! print:p-0! print:shadow-none! compact:p-4.5"
      >
        <gf-availability-editor [practitioner]="person" (closed)="selected.set(null)" />
      </section>
    }
    @if (pendingPerson(); as person) {
      <gf-dialog title="Descartar alterações?" (closed)="pendingPerson.set(null)">
        <p class="m-0">
          O horário de {{ selected()?.name }} tem alterações que ainda não foram guardadas. Ao
          escolher {{ person.name }}, o que introduziu é perdido.
        </p>
        <div class="mt-6 flex flex-wrap justify-end gap-2">
          <button #keepEditingBtn gfButton variant="secondary" (click)="pendingPerson.set(null)">
            Continuar a editar
          </button>
          <button gfButton variant="danger" (click)="confirmPerson()">Descartar e trocar</button>
        </div>
      </gf-dialog>
    }
  `,
  styles: `
    :host {
      display: block;
      max-width: 1200px;
      margin: auto;
    }
    .loading {
      display: grid;
      gap: 0.75rem;
    }
    [gfCard] {
      padding: 1.5rem;
      margin-top: 1rem;
    }
    button {
      margin: 0.4rem;
    }
    [gfCard] h2 {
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
  protected readonly pendingPerson = signal<Practitioner | null>(null);
  private readonly api = inject(ClinicApi);
  private readonly injector = inject(Injector);
  private readonly editor = viewChild(AvailabilityEditor);
  private readonly keepEditingBtn = viewChild<ElementRef<HTMLButtonElement>>('keepEditingBtn');

  constructor() {
    this.load();
  }

  /** Replacing the practitioner would destroy the editor, so unsaved work asks first. */
  protected choose(person: Practitioner): void {
    if (this.selected()?.id === person.id) return;
    if (this.editor()?.hasUnsavedChanges()) {
      this.pendingPerson.set(person);
      afterNextRender(() => this.keepEditingBtn()?.nativeElement.focus(), {
        injector: this.injector,
      });
      return;
    }
    this.selected.set(person);
  }

  protected confirmPerson(): void {
    const person = this.pendingPerson();
    if (!person) return;
    this.pendingPerson.set(null);
    this.selected.set(person);
  }

  /** A failed read must be retryable and must never look like an empty clinic. */
  protected load(): void {
    this.loading.set(true);
    this.error.set('');
    this.api.practitioners().subscribe({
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
