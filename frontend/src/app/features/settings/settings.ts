import { ChangeDetectionStrategy, Component, DestroyRef, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { RouterLink } from '@angular/router';
import { Workspace } from '../../core/models';
import { PagedList } from '../../core/paged-list';
import { Pagination } from '../../shared/pagination';
import { errorMessage } from '../../core/errors';
import { euros } from '../../core/clinic-time';
import { Icon } from '../../shared/icon';
@Component({
  selector: 'gf-settings',
  imports: [ReactiveFormsModule, Icon, RouterLink, Pagination],
  templateUrl: './settings.html',
  styleUrl: './settings.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Settings {
  private readonly session = inject(Session);
  protected readonly workspace = signal<Workspace | null>(null);
  protected readonly savingWorkspace = signal(false);
  protected readonly workspaceForm = inject(FormBuilder).nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    timeZone: ['Europe/Lisbon', Validators.required],
  });
  protected async saveWorkspace(): Promise<void> {
    const original = this.workspace();
    this.workspaceForm.markAllAsTouched();
    if (!original || this.workspaceForm.invalid || this.savingWorkspace()) return;
    this.savingWorkspace.set(true);
    this.error.set('');
    this.notice.set('');
    try {
      const workspace = await firstValueFrom(
        this.api.updateWorkspace(this.workspaceForm.getRawValue(), original),
      );
      this.workspace.set(workspace);
      this.workspaceForm.reset({ name: workspace.name, timeZone: workspace.timeZone });
      this.session.user.update((user) =>
        user ? { ...user, clinicName: workspace.name, timeZone: workspace.timeZone } : null,
      );
      this.notice.set('Espaço de trabalho guardado.');
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.savingWorkspace.set(false);
    }
  }
  private readonly api = inject(ClinicApi);
  private readonly fb = inject(FormBuilder);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly services = new PagedList((query, page, size) =>
    this.api.servicesPage(query, page, size),
  );
  protected readonly practitioners = new PagedList((query, page, size) =>
    this.api.practitionersPage(query, page, size),
  );
  protected readonly showServiceForm = signal(false);
  protected readonly showPractitionerForm = signal(false);
  protected readonly loading = signal(true);
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly savingService = signal(false);
  protected readonly savingPractitioner = signal(false);
  protected readonly euros = euros;
  protected readonly serviceForm = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    durationMinutes: [45, [Validators.required, Validators.min(5), Validators.max(480)]],
    price: [0, [Validators.required, Validators.min(0), Validators.max(999999.99)]],
  });
  protected readonly practitionerForm = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
  });
  constructor() {
    this.load();
  }
  protected load(): void {
    this.loading.set(true);
    this.error.set('');
    this.api
      .workspace()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (workspace) => {
          this.workspace.set(workspace);
          this.workspaceForm.reset({ name: workspace.name, timeZone: workspace.timeZone });
          this.loading.set(false);
        },
        error: (e) => {
          this.error.set(errorMessage(e));
          this.loading.set(false);
        },
      });
  }
  protected async addService(): Promise<void> {
    this.serviceForm.markAllAsTouched();
    if (this.serviceForm.invalid || this.savingService()) return;
    this.savingService.set(true);
    this.error.set('');
    this.notice.set('');
    try {
      await firstValueFrom(this.api.createService(this.serviceForm.getRawValue()));
      this.services.reload(true);
      this.showServiceForm.set(false);
      this.serviceForm.reset({ name: '', durationMinutes: 45, price: 0 });
      this.notice.set('Serviço criado. Já pode ser usado nas marcações.');
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.savingService.set(false);
    }
  }
  protected async addPractitioner(): Promise<void> {
    this.practitionerForm.markAllAsTouched();
    if (this.practitionerForm.invalid || this.savingPractitioner()) return;
    this.savingPractitioner.set(true);
    this.error.set('');
    this.notice.set('');
    try {
      await firstValueFrom(this.api.createPractitioner(this.practitionerForm.getRawValue().name));
      this.practitioners.reload(true);
      this.showPractitionerForm.set(false);
      this.practitionerForm.reset();
      this.notice.set('Profissional criado. Já aparece na agenda.');
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.savingPractitioner.set(false);
    }
  }
}
