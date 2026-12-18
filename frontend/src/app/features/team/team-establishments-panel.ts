import {
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  input,
  output,
  signal,
  viewChild,
  type WritableSignal,
} from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { Auth, Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import { CreatedEstablishment, TeamApi } from '../../core/team-api';
import { Dialog } from '../../shared/dialog';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { ToastService } from '../../shared/ui/toast';

/** 412 means the record changed since it was loaded: reload the fresh copy before offering retry. */
const isConflict = (e: unknown) => e instanceof HttpErrorResponse && e.status === 412;

/** Organization establishments list, creation form, inline edit and suspension confirmation. */
@Component({
  selector: 'gf-team-establishments-panel',
  imports: [ReactiveFormsModule, Dialog, UI_PRIMITIVES],
  templateUrl: './team-establishments-panel.html',
  styleUrl: './team-establishments-panel.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class TeamEstablishmentsPanel {
  readonly mode = input.required<string>();
  readonly establishments = input.required<readonly CreatedEstablishment[]>();
  readonly loading = input.required<boolean>();
  readonly error = input.required<string>();
  readonly externalBusy = input(false);
  readonly reloadEstablishments = input.required<() => Promise<CreatedEstablishment[]>>();

  readonly retryRequested = output<void>();
  readonly establishmentUpdated = output<CreatedEstablishment>();

  protected readonly timeZoneLabels: Readonly<Record<string, string>> = {
    'Europe/Lisbon': 'Portugal Continental',
    'Atlantic/Madeira': 'Madeira',
    'Atlantic/Azores': 'Açores',
  };

  private readonly api = inject(TeamApi);
  private readonly auth = inject(Auth);
  protected readonly session = inject(Session);
  private readonly fb = inject(FormBuilder);
  private readonly toast = inject(ToastService);

  readonly working = signal(false);
  protected readonly busy = computed(() => this.externalBusy() || this.working());
  protected readonly creatingEstablishment = signal(false);
  protected readonly showEstablishmentForm = signal(false);
  protected readonly editingEstablishment = signal<CreatedEstablishment | null>(null);
  /** Establishment waiting for confirmation before its access is suspended. */
  protected readonly suspending = signal<CreatedEstablishment | null>(null);
  protected readonly suspensionError = signal('');

  protected readonly establishmentEdit =
    viewChild<ElementRef<HTMLFormElement>>('establishmentEdit');

  protected readonly establishmentForm = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    timeZone: ['Europe/Lisbon', [Validators.required]],
  });

  protected readonly establishmentEditForm = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    timeZone: ['Europe/Lisbon', Validators.required],
    active: [true],
  });

  hasUnsavedChanges(): boolean {
    return (
      this.establishmentForm.dirty ||
      (!!this.editingEstablishment() && this.establishmentEditForm.dirty)
    );
  }

  protected editEstablishment(establishment: CreatedEstablishment): void {
    this.editingEstablishment.set(establishment);
    this.establishmentEditForm.reset({
      name: establishment.name,
      timeZone: establishment.timeZone,
      active: establishment.active,
    });
    this.focusEstablishmentEdit();
  }

  private focusEstablishmentEdit(): void {
    setTimeout(() => {
      const form = this.establishmentEdit()?.nativeElement;
      form?.scrollIntoView?.({ block: 'start' });
      form?.querySelector<HTMLElement>('input')?.focus({ preventScroll: true });
    });
  }

  protected async saveEstablishment(): Promise<void> {
    const establishment = this.editingEstablishment();
    this.establishmentEditForm.markAllAsTouched();
    if (!establishment || this.busy() || this.establishmentEditForm.invalid) return;
    // Suspending blocks access to the workspace: it always needs an explicit confirmation.
    if (establishment.active && !this.establishmentEditForm.controls.active.value) {
      this.suspensionError.set('');
      this.suspending.set(establishment);
      return;
    }
    await this.persistEstablishment(establishment);
  }

  protected async confirmSuspension(): Promise<void> {
    const establishment = this.suspending();
    if (!establishment || this.busy()) return;
    // The dialog stays open until the request resolves: a failure keeps target and draft visible.
    if (await this.persistEstablishment(establishment, this.suspensionError)) {
      this.suspending.set(null);
    }
  }

  private async persistEstablishment(
    establishment: CreatedEstablishment,
    inlineError?: WritableSignal<string>,
  ): Promise<boolean> {
    this.working.set(true);
    inlineError?.set('');
    try {
      const updated = await firstValueFrom(
        this.api.updateEstablishment(establishment, this.establishmentEditForm.getRawValue()),
      );
      this.establishmentUpdated.emit(updated);
      this.editingEstablishment.set(null);
      this.toast.show('Gabinete atualizado.', { tone: 'success' });
      if (updated.id === this.session.user()?.clinicId) {
        await this.refreshSavedEstablishment(updated.id);
      }
      return true;
    } catch (e) {
      if (isConflict(e)) await this.reloadEstablishment(establishment);
      const message = errorMessage(e);
      if (inlineError) inlineError.set(message);
      else this.toast.show(message, { tone: 'danger' });
      return false;
    } finally {
      this.working.set(false);
    }
  }

  private async refreshSavedEstablishment(id: string): Promise<void> {
    try {
      await this.auth.selectEstablishment(id);
    } catch {
      this.toast.show(
        'Não foi possível atualizar a sessão. Atualize a página para ver os dados do gabinete no cabeçalho.',
        { tone: 'warning' },
      );
    }
  }

  /** Reloads the list after a 412 and refreshes the open editors without touching the draft. */
  private async reloadEstablishment(establishment: CreatedEstablishment): Promise<void> {
    const list = await this.reloadEstablishments()();
    const fresh = list.find((e) => e.id === establishment.id);
    if (!fresh) return;
    this.editingEstablishment.update((current) => (current?.id === fresh.id ? fresh : current));
    this.suspending.update((current) => (current?.id === fresh.id ? fresh : current));
  }

  protected async createEstablishment(): Promise<void> {
    this.establishmentForm.markAllAsTouched();
    if (this.busy() || this.creatingEstablishment() || this.establishmentForm.invalid) return;
    this.creatingEstablishment.set(true);
    try {
      const res = await firstValueFrom(
        this.api.createEstablishment(this.establishmentForm.getRawValue()),
      );
      this.establishmentForm.reset({ name: '', timeZone: 'Europe/Lisbon' });
      await this.reloadEstablishments()();
      this.toast.show(
        `Gabinete "${res.name}" criado com sucesso. Já pode atribuir funcionários a este gabinete.`,
        { tone: 'success' },
      );
    } catch (e) {
      this.toast.show(errorMessage(e), { tone: 'danger' });
    } finally {
      this.creatingEstablishment.set(false);
    }
  }
}
