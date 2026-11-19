import { ChangeDetectionStrategy, Component, DestroyRef, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { firstValueFrom, of } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { RouterLink } from '@angular/router';
import { Workspace, Service, Practitioner, CatalogType, Equipment } from '../../core/models';
import { PagedList } from '../../core/paged-list';
import { Pagination } from '../../shared/pagination';
import { errorMessage } from '../../core/errors';
import { euros } from '../../core/clinic-time';
import { Icon } from '../../shared/icon';
import { AvailabilityEditor } from '../availability/availability-editor';
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
@Component({
  selector: 'gf-settings',
  imports: [
    ReactiveFormsModule,
    Icon,
    RouterLink,
    Pagination,
    AvailabilityEditor,
    PageHeader,
    UI_PRIMITIVES,
  ],
  templateUrl: './settings.html',
  styleUrl: './settings.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Settings {
  protected readonly skeletonRows = [1, 2, 3];
  protected readonly availabilityPractitioner = signal<Practitioner | null>(null);
  protected readonly session = inject(Session);
  protected readonly workspace = signal<Workspace | null>(null);
  protected readonly savingWorkspace = signal(false);
  protected readonly ticketPreset = signal('80');
  protected setTicketPreset(value: string): void {
    this.ticketPreset.set(value);
    if (value !== 'custom') this.workspaceForm.controls.ticketWidthMm.setValue(Number(value));
  }
  private resetWorkspace(workspace: Workspace): void {
    const width = workspace.ticketWidthMm ?? 80;
    this.workspaceForm.reset({
      name: workspace.name,
      timeZone: workspace.timeZone,
      ticketWidthMm: width,
    });
    this.ticketPreset.set(width === 58 || width === 80 ? String(width) : 'custom');
  }
  protected readonly workspaceForm = inject(FormBuilder).nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    timeZone: ['Europe/Lisbon', Validators.required],
    ticketWidthMm: [
      80,
      [Validators.required, Validators.min(40), Validators.max(210), Validators.pattern(/^\d+$/)],
    ],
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
      this.resetWorkspace(workspace);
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
    this.session.user()?.organizationId
      ? of({ items: [] as Practitioner[], page, pageSize: size, totalCount: 0, totalPages: 1 })
      : this.api.practitionersPage(query, page, size),
  );
  protected readonly editingService = signal<Service | null>(null);
  protected readonly editingPractitioner = signal<Practitioner | null>(null);
  protected readonly types = signal<CatalogType[]>([]);
  protected readonly typesError = signal('');
  protected readonly editingType = signal<CatalogType | null>(null);
  protected readonly savingType = signal(false);
  protected readonly typeForm = this.fb.nonNullable.group({
    kind: ['Service' as CatalogType['kind'], Validators.required],
    name: ['', [Validators.required, Validators.maxLength(100)]],
  });
  protected typesFor(kind: CatalogType['kind']): CatalogType[] {
    return this.types().filter((t) => t.kind === kind);
  }
  protected typeName(id?: string | null): string {
    return this.types().find((t) => t.id === id)?.name ?? 'Sem tipo';
  }
  protected loadTypes(): void {
    this.typesError.set('');
    this.api
      .catalogTypes()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (types) => this.types.set(types),
        error: (e) => this.typesError.set(errorMessage(e)),
      });
  }
  protected editType(type: CatalogType): void {
    this.editingType.set(type);
    this.typeForm.reset({ kind: type.kind, name: type.name });
  }
  protected cancelType(): void {
    this.editingType.set(null);
    this.typeForm.reset({ kind: 'Service', name: '' });
  }
  protected async saveType(): Promise<void> {
    this.typeForm.markAllAsTouched();
    if (this.typeForm.invalid || this.savingType()) return;
    this.savingType.set(true);
    this.typesError.set('');
    try {
      await firstValueFrom(
        this.api.saveCatalogType(this.typeForm.getRawValue(), this.editingType()),
      );
      this.cancelType();
      this.loadTypes();
      this.notice.set('Tipo guardado.');
    } catch (e) {
      this.typesError.set(errorMessage(e));
    } finally {
      this.savingType.set(false);
    }
  }
  protected readonly equipment = signal<Equipment[]>([]);
  protected readonly equipmentError = signal('');
  protected readonly editingEquipment = signal<Equipment | null>(null);
  protected readonly savingEquipment = signal(false);
  protected readonly equipmentForm = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
  });
  protected loadEquipment(): void {
    this.equipmentError.set('');
    this.api
      .equipment()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (items) => this.equipment.set(items),
        error: (e) => this.equipmentError.set(errorMessage(e)),
      });
  }
  protected equipmentName(id?: string | null): string {
    if (!id) return '';
    const item = this.equipment().find((e) => e.id === id);
    if (!item) return 'Máquina';
    return item.active ? item.name : `${item.name} (desativada)`;
  }
  /** Active machines, plus the one the edited service already uses even if deactivated. */
  protected equipmentOptions(): Equipment[] {
    const current = this.editingService()?.equipmentId;
    return this.equipment().filter((e) => e.active || e.id === current);
  }
  protected editEquipment(item: Equipment): void {
    this.editingEquipment.set(item);
    this.equipmentForm.reset({ name: item.name });
  }
  protected cancelEquipment(): void {
    this.editingEquipment.set(null);
    this.equipmentForm.reset({ name: '' });
  }
  protected async saveEquipment(): Promise<void> {
    this.equipmentForm.markAllAsTouched();
    if (this.equipmentForm.invalid || this.savingEquipment()) return;
    const original = this.editingEquipment();
    const saved = await this.persistEquipment(
      { name: this.equipmentForm.getRawValue().name, active: original?.active ?? true },
      original,
      original ? 'Máquina guardada.' : 'Máquina adicionada. Associe-a aos serviços que a usam.',
    );
    // On failure the typed name stays in the form.
    if (saved) this.cancelEquipment();
  }
  // Reversible: a deactivated machine keeps its bookings and can be reactivated.
  protected async toggleEquipment(item: Equipment): Promise<void> {
    if (this.savingEquipment()) return;
    await this.persistEquipment(
      { name: item.name, active: !item.active },
      item,
      item.active
        ? `«${item.name}» desativada. As marcações existentes mantêm-se; deixa de haver novas vagas com esta máquina.`
        : `«${item.name}» reativada.`,
    );
  }
  private async persistEquipment(
    value: { name: string; active: boolean },
    original: Equipment | null,
    message: string,
  ): Promise<boolean> {
    this.savingEquipment.set(true);
    this.equipmentError.set('');
    this.notice.set('');
    try {
      await firstValueFrom(this.api.saveEquipment(value, original));
      this.loadEquipment();
      this.notice.set(message);
      return true;
    } catch (e) {
      this.equipmentError.set(errorMessage(e));
      return false;
    } finally {
      this.savingEquipment.set(false);
    }
  }
  protected readonly showQuickServiceType = signal(false);
  protected readonly newServiceTypeName = signal('');
  protected readonly showQuickPractitionerType = signal(false);
  protected readonly newPractitionerTypeName = signal('');
  protected readonly savingQuickType = signal(false);

  protected async addQuickType(kind: CatalogType['kind']): Promise<void> {
    const name =
      kind === 'Service' ? this.newServiceTypeName().trim() : this.newPractitionerTypeName().trim();
    if (!name || this.savingQuickType()) return;
    this.savingQuickType.set(true);
    this.typesError.set('');
    try {
      const created = await firstValueFrom(this.api.saveCatalogType({ kind, name }, null));
      this.types.update((current) => [...current, created]);
      if (kind === 'Service') {
        this.serviceForm.controls.typeId.setValue(created.id);
        this.newServiceTypeName.set('');
        this.showQuickServiceType.set(false);
      } else {
        this.practitionerForm.controls.typeId.setValue(created.id);
        this.newPractitionerTypeName.set('');
        this.showQuickPractitionerType.set(false);
      }
      this.notice.set(`Tipo «${created.name}» criado e selecionado com sucesso.`);
    } catch (e) {
      this.typesError.set(errorMessage(e));
    } finally {
      this.savingQuickType.set(false);
    }
  }

  protected onServiceTypeSelect(value: string): void {
    if (value === '__NEW__') {
      this.serviceForm.controls.typeId.setValue('');
      this.showQuickServiceType.set(true);
    }
  }

  protected onPractitionerTypeSelect(value: string): void {
    if (value === '__NEW__') {
      this.practitionerForm.controls.typeId.setValue('');
      this.showQuickPractitionerType.set(true);
    }
  }

  protected async createPresetType(kind: CatalogType['kind'], name: string): Promise<void> {
    if (this.savingType()) return;
    this.savingType.set(true);
    try {
      const created = await firstValueFrom(this.api.saveCatalogType({ kind, name }, null));
      this.types.update((current) => [...current, created]);
      this.notice.set(`Tipo «${created.name}» adicionado ao catálogo.`);
    } catch (e) {
      this.typesError.set(errorMessage(e));
    } finally {
      this.savingType.set(false);
    }
  }
  protected editService(service: Service | null): void {
    this.editingService.set(service);
    this.serviceForm.reset({
      name: service?.name ?? '',
      durationMinutes: service?.durationMinutes ?? 45,
      price: service?.price ?? 0,
      typeId: service?.typeId ?? '',
      equipmentId: service?.equipmentId ?? '',
    });
    this.showServiceForm.set(true);
  }
  protected editPractitioner(practitioner: Practitioner | null): void {
    this.editingPractitioner.set(practitioner);
    this.practitionerForm.reset({
      name: practitioner?.name ?? '',
      typeId: practitioner?.typeId ?? '',
    });
    this.showPractitionerForm.set(true);
  }
  protected readonly showServiceForm = signal(false);
  protected readonly showPractitionerForm = signal(false);
  protected readonly loading = signal(true);
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly savingService = signal(false);
  protected readonly savingPractitioner = signal(false);
  protected readonly euros = euros;
  protected readonly serviceForm = this.fb.nonNullable.group({
    typeId: [''],
    equipmentId: [''],
    name: ['', [Validators.required, Validators.maxLength(100)]],
    durationMinutes: [45, [Validators.required, Validators.min(5), Validators.max(480)]],
    price: [0, [Validators.required, Validators.min(0), Validators.max(999999.99)]],
  });
  protected readonly practitionerForm = this.fb.nonNullable.group({
    typeId: [''],
    name: ['', [Validators.required, Validators.maxLength(100)]],
  });
  constructor() {
    this.load();
    this.loadTypes();
    this.loadEquipment();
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
          this.resetWorkspace(workspace);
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
      const original = this.editingService();
      const value = this.serviceForm.getRawValue();
      const data = {
        ...value,
        typeId: value.typeId || null,
        equipmentId: value.equipmentId || null,
      };
      await firstValueFrom(
        original ? this.api.updateService(original, data) : this.api.createService(data),
      );
      this.services.reload(true);
      this.showServiceForm.set(false);
      this.serviceForm.reset({ name: '', durationMinutes: 45, price: 0, equipmentId: '' });
      this.notice.set(
        original ? 'Serviço atualizado.' : 'Serviço criado. Já pode ser usado nas marcações.',
      );
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.savingService.set(false);
    }
  }
  protected async addPractitioner(): Promise<void> {
    if (this.session.user()?.organizationId && !this.editingPractitioner()) {
      this.error.set('Crie a conta em Funcionários e atribua acesso ao gabinete.');
      return;
    }
    this.practitionerForm.markAllAsTouched();
    if (this.practitionerForm.invalid || this.savingPractitioner()) return;
    this.savingPractitioner.set(true);
    this.error.set('');
    this.notice.set('');
    try {
      const original = this.editingPractitioner();
      const value = this.practitionerForm.getRawValue();
      const data = { ...value, typeId: value.typeId || null };
      await firstValueFrom(
        original
          ? this.api.updatePractitioner(original, data)
          : this.api.createPractitioner(data.name, data.typeId),
      );
      this.practitioners.reload(true);
      this.showPractitionerForm.set(false);
      this.practitionerForm.reset();
      this.notice.set(
        original ? 'Profissional atualizado.' : 'Profissional criado. Já aparece na agenda.',
      );
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.savingPractitioner.set(false);
    }
  }
}
