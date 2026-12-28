import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  inject,
  Injector,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { Subscription } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { Practitioner } from '../../core/models';
import { errorMessage } from '../../core/errors';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { Dialog } from '../../shared/dialog';
import { LoadError } from '../../shared/load-error';
import { PageHeader } from '../../shared/ui/page-header';
import { UiButton, UiCard, UiEmptyState, UiSkeleton } from '../../shared/ui/primitives';
import { AvailabilityEditor } from './availability-editor';

@Component({
  selector: 'gf-schedules',
  imports: [
    UiCard,
    AvailabilityEditor,
    Dialog,
    LoadError,
    PageHeader,
    RouterLink,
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
      <gf-load-error class="mb-4" (retry)="load()">{{ error() }}</gf-load-error>
    }
    <section
      gfCard
      class="p-6 print:m-0! print:border-none! print:bg-transparent! print:p-0! print:shadow-none!"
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
      <div class="mt-3 flex flex-wrap gap-2">
        @for (person of practitioners(); track person.id) {
          <button
            type="button"
            gfButton
            [variant]="selected()?.id === person.id ? 'primary' : 'secondary'"
            [attr.aria-pressed]="selected()?.id === person.id"
            (click)="choose(person)"
          >
            {{ person.name }}
          </button>
        } @empty {
          @if (!loading() && !error()) {
            <gf-empty-state
              class="w-full"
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
      </div>
    </section>
    @if (selected(); as person) {
      <section
        gfCard
        class="p-6 print:m-0! print:border-none! print:bg-transparent! print:p-0! print:shadow-none!"
      >
        <gf-availability-editor [practitioner]="person" (closed)="selected.set(null)" />
      </section>
    }
    @if (pendingPerson() || departure.pending()) {
      <gf-dialog title="Descartar alterações?" (closed)="keepEditing()">
        <p class="m-0">
          O horário de {{ selected()?.name }} tem alterações que ainda não foram guardadas.
          @if (pendingPerson(); as person) {
            Ao escolher {{ person.name }}, o que introduziu é perdido.
          } @else {
            Se sair dos horários, o que introduziu é perdido.
          }
        </p>
        <div class="mt-6 flex flex-wrap justify-end gap-2">
          <button #keepEditingBtn gfButton variant="secondary" (click)="keepEditing()">
            Continuar a editar
          </button>
          <button gfButton variant="danger" (click)="discardChanges()">
            {{ departure.pending() ? 'Descartar e sair' : 'Descartar e trocar' }}
          </button>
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
  protected readonly departure = new DraftDeparture();
  private readonly api = inject(ClinicApi);
  private readonly injector = inject(Injector);
  private readonly destroyRef = inject(DestroyRef);
  private loadSubscription: Subscription | null = null;
  private readonly editor = viewChild(AvailabilityEditor);
  private readonly keepEditingBtn = viewChild<ElementRef<HTMLButtonElement>>('keepEditingBtn');

  constructor() {
    this.load();
  }

  /** Replacing the practitioner would destroy the editor, so unsaved work asks first. */
  protected choose(person: Practitioner): void {
    if (this.selected()?.id === person.id) return;
    if (this.hasUnsavedChanges()) {
      this.pendingPerson.set(person);
      afterNextRender(() => this.keepEditingBtn()?.nativeElement.focus(), {
        injector: this.injector,
      });
      return;
    }
    this.openEditor(person);
  }

  hasUnsavedChanges(): boolean {
    return this.editor()?.hasUnsavedChanges() ?? false;
  }

  requestLeaveConfirmation() {
    this.pendingPerson.set(null);
    return this.departure.request();
  }

  protected keepEditing(): void {
    this.pendingPerson.set(null);
    this.departure.answer(false);
  }

  protected discardChanges(): void {
    if (this.departure.pending()) {
      this.departure.answer(true);
      return;
    }
    const person = this.pendingPerson();
    if (!person) return;
    this.pendingPerson.set(null);
    this.openEditor(person);
  }

  private openEditor(person: Practitioner): void {
    this.selected.set(person);
    afterNextRender(() => this.editor()?.focusHeading(), { injector: this.injector });
  }

  /** A failed read must be retryable and must never look like an empty clinic. */
  protected load(): void {
    this.loadSubscription?.unsubscribe();
    this.loading.set(true);
    this.error.set('');
    this.loadSubscription = this.api
      .practitioners()
      .pipe(takeUntilDestroyed(this.destroyRef))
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
