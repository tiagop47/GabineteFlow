import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { euros } from '../../core/format';
import { errorDetails } from '../../core/errors';
import { CatalogType, Equipment, Service } from '../../core/models';
import { PagedList } from '../../core/paged-list';
import { Dialog } from '../../shared/dialog';
import { ErrorReference } from '../../shared/error-reference';
import { Icon } from '../../shared/icon';
import { Pagination } from '../../shared/pagination';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { ToastService } from '../../shared/ui/toast';

type ServiceStatusFilter = 'all' | 'active' | 'inactive';
type PendingServiceAction =
  { kind: 'edit'; service: Service } | { kind: 'new' } | { kind: 'close' };

@Component({
  selector: 'gf-settings-services-section',
  imports: [ReactiveFormsModule, Icon, Dialog, ErrorReference, Pagination, UI_PRIMITIVES],
  templateUrl: './settings-services-section.html',
  styleUrl: './settings-services-section.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
})
export class SettingsServicesSection {
  readonly types = input.required<readonly CatalogType[]>();
  readonly equipment = input.required<readonly Equipment[]>();
  readonly catalogTypeCreated = output<CatalogType>();

  private readonly api = inject(ClinicApi);
  private readonly fb = inject(FormBuilder);
  private readonly toast = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);

  protected readonly skeletonRows = [1, 2, 3];
  protected readonly euros = euros;
  protected readonly notice = signal('');
  protected readonly serviceStatus = signal<ServiceStatusFilter>('all');
  protected readonly serviceStatusOptions = [
    { value: 'all', label: 'Todos' },
    { value: 'active', label: 'Ativos' },
    { value: 'inactive', label: 'Inativos' },
  ] as const;

  protected readonly confirmDeactivateService = signal<Service | null>(null);
  protected readonly pendingServiceAction = signal<PendingServiceAction | null>(null);
  protected readonly togglingServiceId = signal<string | null>(null);
  protected readonly servicesError = signal('');
  protected readonly servicesErrorRef = signal<string | null>(null);
  protected readonly editingService = signal<Service | null>(null);
  protected readonly showServiceForm = signal(false);
  protected readonly savingService = signal(false);
  protected readonly showQuickServiceType = signal(false);
  protected readonly newServiceTypeName = signal('');
  protected readonly savingQuickType = signal(false);

  protected readonly services = new PagedList((query, page, size) =>
    this.api.servicesPage(query, page, size, this.serviceStatus()),
  );

  protected readonly serviceForm = this.fb.nonNullable.group({
    typeId: [''],
    equipmentId: [''],
    machineOnly: [false],
    name: ['', [Validators.required, Validators.maxLength(100)]],
    description: ['', [Validators.maxLength(500)]],
    durationMinutes: [45, [Validators.required, Validators.min(5), Validators.max(480)]],
    price: [0, [Validators.required, Validators.min(0), Validators.max(999999.99)]],
  });

  hasUnsavedChanges(): boolean {
    if (!this.showServiceForm()) return false;
    const raw = this.serviceForm.getRawValue();
    const baseline = this.serviceBaseline(this.editingService());
    const pairs: [unknown, unknown][] = [
      [raw.name, baseline.name],
      [Number(raw.durationMinutes), baseline.durationMinutes],
      [Number(raw.price), baseline.price],
      [raw.typeId, baseline.typeId],
      [raw.equipmentId, baseline.equipmentId],
      [raw.machineOnly, baseline.machineOnly],
      [raw.description, baseline.description],
    ];
    return pairs.some(([current, initial]) => current !== initial);
  }

  protected reloadServices(): void {
    this.servicesError.set('');
    this.servicesErrorRef.set(null);
    this.services.reload();
  }

  protected setServiceStatus(status: ServiceStatusFilter): void {
    if (this.serviceStatus() === status) return;
    this.confirmDeactivateService.set(null);
    this.servicesError.set('');
    this.servicesErrorRef.set(null);
    this.serviceStatus.set(status);
    this.services.reload(true);
  }

  protected requestToggleService(service: Service): void {
    if (this.togglingServiceId()) return;
    if (service.active) {
      this.confirmDeactivateService.set(service);
      return;
    }
    void this.applyServiceActive(service, true);
  }

  protected async confirmServiceDeactivation(): Promise<void> {
    const target = this.confirmDeactivateService();
    if (!target) return;
    await this.applyServiceActive(target, false);
  }

  protected serviceTypes(currentId?: string | null): CatalogType[] {
    return this.types().filter(
      (t) => t.kind === 'Service' && (t.active !== false || (!!currentId && t.id === currentId)),
    );
  }

  protected typeName(id?: string | null): string {
    const found = this.types().find((t) => t.id === id);
    if (!found) return 'Sem tipo';
    return found.active === false ? `${found.name} (arquivado)` : found.name;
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

  protected async addQuickServiceType(): Promise<void> {
    const name = this.newServiceTypeName().trim();
    if (!name || this.savingQuickType()) return;
    this.savingQuickType.set(true);
    try {
      const created = await firstValueFrom(
        this.api
          .saveCatalogType({ kind: 'Service', name }, null)
          .pipe(takeUntilDestroyed(this.destroyRef)),
        { defaultValue: undefined },
      );
      if (this.destroyRef.destroyed || !created) return;
      this.catalogTypeCreated.emit(created);
      this.serviceForm.controls.typeId.setValue(created.id);
      this.newServiceTypeName.set('');
      this.showQuickServiceType.set(false);
      this.showSuccess(`Tipo «${created.name}» criado e selecionado com sucesso.`);
    } catch (error) {
      if (this.destroyRef.destroyed) return;
      this.setError(error);
    } finally {
      if (!this.destroyRef.destroyed) this.savingQuickType.set(false);
    }
  }

  protected editService(service: Service | null): void {
    if (this.showServiceForm() && this.hasUnsavedChanges()) {
      this.pendingServiceAction.set(service ? { kind: 'edit', service } : { kind: 'new' });
      return;
    }
    this.applyEditService(service);
  }

  protected requestCloseServiceForm(): void {
    if (this.showServiceForm() && this.hasUnsavedChanges()) {
      this.pendingServiceAction.set({ kind: 'close' });
      return;
    }
    this.closeServiceForm();
  }

  protected confirmDiscardServiceChanges(): void {
    const pending = this.pendingServiceAction();
    this.pendingServiceAction.set(null);
    if (!pending) return;
    if (pending.kind === 'close') {
      this.closeServiceForm();
    } else if (pending.kind === 'new') {
      this.applyEditService(null);
    } else {
      this.applyEditService(pending.service);
    }
  }

  protected async saveService(): Promise<void> {
    this.serviceForm.markAllAsTouched();
    if (this.serviceForm.invalid || this.savingService()) return;
    this.savingService.set(true);
    this.servicesError.set('');
    this.servicesErrorRef.set(null);
    this.notice.set('');
    try {
      const original = this.editingService();
      const { machineOnly, ...value } = this.serviceForm.getRawValue();
      const data = {
        ...value,
        typeId: value.typeId || null,
        equipmentId: value.equipmentId || null,
        occupiesPractitioner: !value.equipmentId || !machineOnly,
        description: value.description.trim() || null,
      };
      const saved = await firstValueFrom(
        (original ? this.api.updateService(original, data) : this.api.createService(data)).pipe(
          takeUntilDestroyed(this.destroyRef),
        ),
        { defaultValue: undefined },
      );
      if (this.destroyRef.destroyed || !saved) return;
      this.services.reload(true);
      this.closeServiceForm();
      this.showSuccess(
        original ? 'Serviço atualizado.' : 'Serviço criado. Já pode ser usado nas marcações.',
      );
    } catch (error) {
      if (this.destroyRef.destroyed) return;
      this.setError(error);
    } finally {
      if (!this.destroyRef.destroyed) this.savingService.set(false);
    }
  }

  private async applyServiceActive(service: Service, active: boolean): Promise<void> {
    if (this.togglingServiceId()) return;
    this.togglingServiceId.set(service.id);
    this.servicesError.set('');
    this.servicesErrorRef.set(null);
    this.notice.set('');
    try {
      const updated = await firstValueFrom(
        this.api.setServiceActive(service, active).pipe(takeUntilDestroyed(this.destroyRef)),
        { defaultValue: undefined },
      );
      if (this.destroyRef.destroyed || !updated) return;
      if (this.editingService()?.id === service.id) {
        if (updated.id === service.id) this.editingService.set(updated);
        else {
          this.editingService.set(null);
          this.showServiceForm.set(false);
        }
      }
      this.confirmDeactivateService.set(null);
      this.services.reload();
      this.showSuccess(
        active
          ? `Serviço «${service.name}» reativado.`
          : `Serviço «${service.name}» desativado. As marcações existentes mantêm-se.`,
      );
    } catch (error) {
      if (this.destroyRef.destroyed) return;
      this.confirmDeactivateService.set(null);
      this.setError(error);
    } finally {
      if (!this.destroyRef.destroyed) this.togglingServiceId.set(null);
    }
  }

  private serviceBaseline(original: Service | null) {
    return {
      name: original?.name ?? '',
      durationMinutes: original?.durationMinutes ?? 45,
      price: original?.price ?? 0,
      typeId: original?.typeId ?? '',
      equipmentId: original?.equipmentId ?? '',
      machineOnly: original?.occupiesPractitioner === false,
      description: original?.description ?? '',
    };
  }

  private applyEditService(service: Service | null): void {
    this.editingService.set(service);
    this.serviceForm.reset({
      name: service?.name ?? '',
      durationMinutes: service?.durationMinutes ?? 45,
      price: service?.price ?? 0,
      typeId: service?.typeId ?? '',
      equipmentId: service?.equipmentId ?? '',
      machineOnly: service?.occupiesPractitioner === false,
      description: service?.description ?? '',
    });
    this.showServiceForm.set(true);
  }

  private closeServiceForm(): void {
    this.editingService.set(null);
    this.showServiceForm.set(false);
    this.serviceForm.reset({
      name: '',
      description: '',
      durationMinutes: 45,
      price: 0,
      typeId: '',
      equipmentId: '',
      machineOnly: false,
    });
  }

  private showSuccess(message: string): void {
    this.notice.set(message);
    this.toast.show(message, { tone: 'success' });
  }

  private setError(error: unknown): void {
    const details = errorDetails(error);
    this.servicesError.set(details.message);
    this.servicesErrorRef.set(details.reference);
  }
}
