import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  signal,
} from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { firstValueFrom, of } from 'rxjs';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { Workspace, Service, Practitioner, CatalogType, Equipment } from '../../core/models';
import { PagedList } from '../../core/paged-list';
import { Pagination } from '../../shared/pagination';
import { errorDetails } from '../../core/errors';
import { euros } from '../../core/clinic-time';
import { Icon } from '../../shared/icon';
import { Dialog } from '../../shared/dialog';
import { ErrorReference } from '../../shared/error-reference';
import { AvailabilityEditor } from '../availability/availability-editor';
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { ToastService } from '../../shared/ui/toast';

type SettingsTab = 'servicos' | 'maquinas' | 'tipos' | 'equipa' | 'gabinete';

const DEFAULT_SETTINGS_TAB: SettingsTab = 'servicos';
const SETTINGS_TAB_IDS: readonly SettingsTab[] = [
  'servicos',
  'maquinas',
  'tipos',
  'equipa',
  'gabinete',
];

function parseSettingsTab(value: string | null | undefined): SettingsTab {
  return SETTINGS_TAB_IDS.includes(value as SettingsTab)
    ? (value as SettingsTab)
    : DEFAULT_SETTINGS_TAB;
}

@Component({
  selector: 'gf-settings',
  imports: [
    ReactiveFormsModule,
    Icon,
    Dialog,
    ErrorReference,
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
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly toast = inject(ToastService);
  protected readonly session = inject(Session);
  protected readonly sectionNotices = signal<Partial<Record<SettingsTab, string>>>({});
  protected sectionNotice(tab: SettingsTab): string {
    return this.sectionNotices()[tab] ?? '';
  }
  private clearSectionNotice(tab: SettingsTab): void {
    this.sectionNotices.update((current) => {
      if (!current[tab]) return current;
      const next = { ...current };
      delete next[tab];
      return next;
    });
  }
  private showSuccess(tab: SettingsTab, message: string): void {
    this.sectionNotices.update((current) => ({ ...current, [tab]: message }));
    this.toast.show(message, { tone: 'success' });
  }
  private setSectionError(
    messageSignal: ReturnType<typeof signal<string>>,
    refSignal: ReturnType<typeof signal<string | null>>,
    error: unknown,
  ): void {
    const details = errorDetails(error);
    messageSignal.set(details.message);
    refSignal.set(details.reference);
  }
  protected readonly activeTab = signal<SettingsTab>(
    parseSettingsTab(this.route.snapshot.queryParamMap.get('tab')),
  );
  protected readonly settingsTabs = computed(() =>
    SETTINGS_TAB_IDS.map((id) => ({
      id,
      label:
        id === 'servicos'
          ? 'Serviços'
          : id === 'maquinas'
            ? 'Máquinas'
            : id === 'tipos'
              ? 'Tipos'
              : id === 'equipa'
                ? this.session.user()?.organizationId
                  ? 'Funcionários'
                  : 'Profissionais'
                : 'Gabinete',
    })),
  );
  protected readonly availabilityPractitioner = signal<Practitioner | null>(null);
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
    this.errorRef.set(null);
    this.clearSectionNotice('gabinete');
    try {
      const workspace = await firstValueFrom(
        this.api.updateWorkspace(this.workspaceForm.getRawValue(), original),
      );
      this.workspace.set(workspace);
      this.resetWorkspace(workspace);
      this.session.user.update((user) =>
        user ? { ...user, clinicName: workspace.name, timeZone: workspace.timeZone } : null,
      );
      this.showSuccess('gabinete', 'Espaço de trabalho guardado.');
    } catch (error) {
      this.setSectionError(this.error, this.errorRef, error);
    } finally {
      this.savingWorkspace.set(false);
    }
  }
  private readonly api = inject(ClinicApi);
  private readonly fb = inject(FormBuilder);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly serviceStatus = signal<'all' | 'active' | 'inactive'>('all');
  protected readonly serviceStatusOptions = [
    { value: 'all', label: 'Todos' },
    { value: 'active', label: 'Ativos' },
    { value: 'inactive', label: 'Inativos' },
  ] as const;
  protected readonly confirmDeactivateService = signal<Service | null>(null);
  protected readonly pendingServiceAction = signal<
    { kind: 'edit'; service: Service } | { kind: 'new' } | { kind: 'close' } | null
  >(null);
  protected readonly togglingServiceId = signal<string | null>(null);
  protected readonly servicesError = signal('');
  protected readonly servicesErrorRef = signal<string | null>(null);
  protected readonly services = new PagedList((query, page, size) =>
    this.api.servicesPage(query, page, size, this.serviceStatus()),
  );
  protected reloadServices(): void {
    this.servicesError.set('');
    this.servicesErrorRef.set(null);
    this.services.reload();
  }
  protected setServiceStatus(status: 'all' | 'active' | 'inactive'): void {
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
  private async applyServiceActive(service: Service, active: boolean): Promise<void> {
    if (this.togglingServiceId()) return;
    this.togglingServiceId.set(service.id);
    this.servicesError.set('');
    this.servicesErrorRef.set(null);
    this.clearSectionNotice('servicos');
    try {
      const updated = await firstValueFrom(this.api.setServiceActive(service, active));
      if (this.editingService()?.id === service.id) {
        if (updated?.id === service.id) this.editingService.set(updated);
        else {
          this.editingService.set(null);
          this.showServiceForm.set(false);
        }
      }
      this.confirmDeactivateService.set(null);
      this.services.reload();
      this.showSuccess(
        'servicos',
        active
          ? `Serviço «${service.name}» reativado.`
          : `Serviço «${service.name}» desativado. As marcações existentes mantêm-se.`,
      );
    } catch (e) {
      this.confirmDeactivateService.set(null);
      this.setSectionError(this.servicesError, this.servicesErrorRef, e);
    } finally {
      this.togglingServiceId.set(null);
    }
  }
  protected readonly practitioners = new PagedList((query, page, size) =>
    this.session.user()?.organizationId
      ? of({ items: [] as Practitioner[], page, pageSize: size, totalCount: 0, totalPages: 1 })
      : this.api.practitionersPage(query, page, size),
  );
  protected readonly editingService = signal<Service | null>(null);
  protected readonly editingPractitioner = signal<Practitioner | null>(null);
  protected readonly types = signal<CatalogType[]>([]);
  protected readonly typesError = signal('');
  protected readonly typesErrorRef = signal<string | null>(null);
  protected readonly editingType = signal<CatalogType | null>(null);
  protected readonly savingType = signal(false);
  protected readonly togglingTypeId = signal<string | null>(null);
  protected readonly typeFormOpen = signal(false);
  protected readonly selectedKind = signal<CatalogType['kind']>('Service');
  protected readonly typeForm = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
  });
  protected readonly filteredTypes = computed(() =>
    this.types().filter((type) => type.kind === this.selectedKind()),
  );
  protected selectKind(kind: CatalogType['kind']): void {
    if (this.selectedKind() === kind) return;
    if (this.editingType()) this.cancelType();
    this.selectedKind.set(kind);
  }
  protected onKindTabKeydown(
    event: KeyboardEvent,
    serviceTab: HTMLButtonElement,
    practitionerTab: HTMLButtonElement,
  ): void {
    let kind: CatalogType['kind'];
    switch (event.key) {
      case 'Home':
        kind = 'Service';
        break;
      case 'End':
        kind = 'Practitioner';
        break;
      case 'ArrowLeft':
      case 'ArrowRight':
        kind = this.selectedKind() === 'Service' ? 'Practitioner' : 'Service';
        break;
      default:
        return;
    }
    event.preventDefault();
    this.selectKind(kind);
    const tab = kind === 'Service' ? serviceTab : practitionerTab;
    tab.focus();
  }
  protected typesFor(kind: CatalogType['kind'], currentId?: string | null): CatalogType[] {
    return this.types().filter(
      (t) => t.kind === kind && (t.active !== false || (!!currentId && t.id === currentId)),
    );
  }
  protected typeName(id?: string | null): string {
    const found = this.types().find((t) => t.id === id);
    if (!found) return 'Sem tipo';
    return found.active === false ? `${found.name} (arquivado)` : found.name;
  }
  protected async toggleTypeActive(type: CatalogType): Promise<void> {
    if (this.savingType() || this.togglingTypeId()) return;
    this.savingType.set(true);
    this.togglingTypeId.set(type.id);
    this.typesError.set('');
    this.typesErrorRef.set(null);
    this.clearSectionNotice('tipos');
    const nextActive = type.active === false;
    try {
      const updated = await firstValueFrom(this.api.setCatalogTypeActive(type, nextActive));
      if (this.editingType()?.id === type.id) {
        if (updated?.id === type.id) this.editingType.set(updated);
        else this.cancelType();
      }
      this.loadTypes();
      this.showSuccess(
        'tipos',
        nextActive ? `Tipo «${type.name}» restaurado.` : `Tipo «${type.name}» arquivado.`,
      );
    } catch (e) {
      this.setSectionError(this.typesError, this.typesErrorRef, e);
    } finally {
      this.togglingTypeId.set(null);
      this.savingType.set(false);
    }
  }
  protected loadTypes(): void {
    this.typesError.set('');
    this.typesErrorRef.set(null);
    this.api
      .catalogTypes()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (types) => {
          this.types.set(types);
          const current = this.editingType();
          if (current) {
            const refreshed = types.find((t) => t.id === current.id);
            if (!refreshed) this.cancelType();
            else if (refreshed.version > current.version) this.editType(refreshed);
          }
        },
        error: (e) => this.setSectionError(this.typesError, this.typesErrorRef, e),
      });
  }
  protected editType(type: CatalogType): void {
    this.editingType.set(type);
    this.typeForm.reset({ name: type.name });
    this.typeFormOpen.set(true);
  }
  protected newType(): void {
    this.editingType.set(null);
    this.typeForm.reset();
    this.typeFormOpen.set(true);
  }
  protected cancelType(): void {
    this.editingType.set(null);
    this.typeForm.reset();
    this.typeFormOpen.set(false);
  }
  protected async saveType(): Promise<void> {
    this.typeForm.markAllAsTouched();
    if (this.typeForm.invalid || this.savingType()) return;
    this.savingType.set(true);
    this.typesError.set('');
    this.typesErrorRef.set(null);
    this.clearSectionNotice('tipos');
    const editing = this.editingType();
    const kind = editing?.kind ?? this.selectedKind();
    try {
      await firstValueFrom(
        this.api.saveCatalogType({ kind, name: this.typeForm.controls.name.value }, editing),
      );
      this.cancelType();
      this.loadTypes();
      this.showSuccess('tipos', 'Tipo guardado.');
    } catch (e) {
      this.setSectionError(this.typesError, this.typesErrorRef, e);
    } finally {
      this.savingType.set(false);
    }
  }
  protected readonly equipment = signal<Equipment[]>([]);
  protected readonly equipmentError = signal('');
  protected readonly equipmentErrorRef = signal<string | null>(null);
  protected readonly editingEquipment = signal<Equipment | null>(null);
  protected readonly confirmDeactivateEquipment = signal<Equipment | null>(null);
  protected readonly togglingEquipmentId = signal<string | null>(null);
  protected readonly equipmentFormOpen = signal(false);
  protected readonly savingEquipment = signal(false);
  protected readonly equipmentForm = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    published: [false],
    publicDescription: ['', [Validators.maxLength(300)]],
    cleanupMinutes: [
      0,
      [Validators.required, Validators.min(0), Validators.max(60), Validators.pattern(/^\d+$/)],
    ],
  });
  protected loadEquipment(): void {
    this.equipmentError.set('');
    this.equipmentErrorRef.set(null);
    this.api
      .equipment()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (items) => {
          this.equipment.set(items);
          const current = this.editingEquipment();
          if (current) {
            const refreshed = items.find((item) => item.id === current.id);
            if (!refreshed) this.cancelEquipment();
            else if (refreshed.version > current.version) this.editEquipment(refreshed);
          }
        },
        error: (e) => this.setSectionError(this.equipmentError, this.equipmentErrorRef, e),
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
  protected newEquipment(): void {
    this.editingEquipment.set(null);
    this.equipmentForm.reset({
      name: '',
      published: false,
      publicDescription: '',
      cleanupMinutes: 0,
    });
    this.equipmentFormOpen.set(true);
  }
  protected editEquipment(item: Equipment): void {
    this.editingEquipment.set(item);
    this.equipmentForm.reset({
      name: item.name,
      published: item.published ?? false,
      publicDescription: item.publicDescription ?? '',
      cleanupMinutes: item.cleanupMinutes ?? 0,
    });
    this.equipmentFormOpen.set(true);
  }
  protected cancelEquipment(): void {
    this.editingEquipment.set(null);
    this.equipmentFormOpen.set(false);
    this.equipmentForm.reset({
      name: '',
      published: false,
      publicDescription: '',
      cleanupMinutes: 0,
    });
  }
  protected async saveEquipment(): Promise<void> {
    this.equipmentForm.markAllAsTouched();
    if (this.equipmentForm.invalid || this.savingEquipment()) return;
    const original = this.editingEquipment();
    const raw = this.equipmentForm.getRawValue();
    const payload = {
      name: raw.name,
      active: original?.active ?? true,
      // This editor has no maintenance control: keep the flag instead of clobbering it.
      inMaintenance: original?.inMaintenance ?? false,
      published: raw.published,
      publicDescription: raw.publicDescription.trim() || null,
      cleanupMinutes: raw.cleanupMinutes,
    };
    const saved = await this.persistEquipment(
      payload,
      original,
      original ? 'Máquina guardada.' : 'Máquina adicionada. Associe-a aos serviços que a usam.',
    );
    // On failure the typed name stays in the form.
    if (saved) this.cancelEquipment();
  }
  // Deactivating blocks new slots for the machine, so require confirmation first.
  protected requestToggleEquipment(item: Equipment): void {
    if (this.savingEquipment() || this.togglingEquipmentId()) return;
    if (item.active) {
      this.confirmDeactivateEquipment.set(item);
      return;
    }
    void this.applyEquipmentActive(item, true);
  }
  protected async confirmEquipmentDeactivation(): Promise<void> {
    const target = this.confirmDeactivateEquipment();
    if (!target) return;
    await this.applyEquipmentActive(target, false);
  }
  private async applyEquipmentActive(item: Equipment, nextActive: boolean): Promise<void> {
    if (this.savingEquipment() || this.togglingEquipmentId()) return;
    this.togglingEquipmentId.set(item.id);
    try {
      await this.persistEquipment(
        {
          name: item.name,
          active: nextActive,
          // Deactivating always exits maintenance; the API rejects inactive + inMaintenance.
          inMaintenance: nextActive && (item.inMaintenance ?? false),
          published: item.published ?? false,
          publicDescription: item.publicDescription ?? null,
        },
        item,
        nextActive
          ? `«${item.name}» reativada.`
          : `«${item.name}» desativada. As marcações existentes mantêm-se; deixa de haver novas vagas com esta máquina.`,
      );
    } finally {
      this.confirmDeactivateEquipment.set(null);
      this.togglingEquipmentId.set(null);
    }
  }
  private async persistEquipment(
    value: {
      name: string;
      active: boolean;
      inMaintenance?: boolean;
      published?: boolean;
      publicDescription?: string | null;
      cleanupMinutes?: number;
    },
    original: Equipment | null,
    message: string,
  ): Promise<boolean> {
    this.savingEquipment.set(true);
    this.equipmentError.set('');
    this.equipmentErrorRef.set(null);
    this.clearSectionNotice('maquinas');
    try {
      const saved = await firstValueFrom(this.api.saveEquipment(value, original));
      if (original && this.editingEquipment()?.id === original.id) {
        if (saved?.id === original.id) this.editingEquipment.set(saved);
        else this.cancelEquipment();
      }
      this.loadEquipment();
      this.showSuccess('maquinas', message);
      return true;
    } catch (e) {
      this.setSectionError(this.equipmentError, this.equipmentErrorRef, e);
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
      this.showSuccess(
        kind === 'Service' ? 'servicos' : 'equipa',
        `Tipo «${created.name}» criado e selecionado com sucesso.`,
      );
    } catch (e) {
      if (kind === 'Service') {
        this.setSectionError(this.servicesError, this.servicesErrorRef, e);
      } else {
        this.setSectionError(this.practitionersError, this.practitionersErrorRef, e);
      }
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
    this.typesError.set('');
    this.typesErrorRef.set(null);
    try {
      const created = await firstValueFrom(this.api.saveCatalogType({ kind, name }, null));
      this.types.update((current) => [...current, created]);
      this.showSuccess('tipos', `Tipo «${created.name}» adicionado ao catálogo.`);
    } catch (e) {
      this.setSectionError(this.typesError, this.typesErrorRef, e);
    } finally {
      this.savingType.set(false);
    }
  }
  protected hasUnsavedServiceChanges(): boolean {
    if (!this.showServiceForm()) return false;
    const raw = this.serviceForm.getRawValue();
    const original = this.editingService();
    return (
      raw.name !== (original?.name ?? '') ||
      Number(raw.durationMinutes) !== (original?.durationMinutes ?? 45) ||
      Number(raw.price) !== (original?.price ?? 0) ||
      raw.typeId !== (original?.typeId ?? '') ||
      raw.equipmentId !== (original?.equipmentId ?? '') ||
      raw.machineOnly !== (original?.occupiesPractitioner === false) ||
      raw.description !== (original?.description ?? '')
    );
  }
  protected editService(service: Service | null): void {
    if (this.showServiceForm() && this.hasUnsavedServiceChanges()) {
      this.pendingServiceAction.set(service ? { kind: 'edit', service } : { kind: 'new' });
      return;
    }
    this.applyEditService(service);
  }
  protected requestCloseServiceForm(): void {
    if (this.showServiceForm() && this.hasUnsavedServiceChanges()) {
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
  protected readonly errorRef = signal<string | null>(null);
  protected readonly practitionersError = signal('');
  protected readonly practitionersErrorRef = signal<string | null>(null);
  protected readonly savingService = signal(false);
  protected readonly savingPractitioner = signal(false);
  protected readonly euros = euros;
  protected readonly serviceForm = this.fb.nonNullable.group({
    typeId: [''],
    equipmentId: [''],
    machineOnly: [false],
    name: ['', [Validators.required, Validators.maxLength(100)]],
    description: ['', [Validators.maxLength(500)]],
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
    this.route.queryParamMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((params) => {
      this.activeTab.set(parseSettingsTab(params.get('tab')));
    });
  }
  protected selectTab(tab: SettingsTab, focusButton = false): void {
    if (focusButton) this.focusTabButton(tab);
    if (tab !== this.activeTab()) {
      void this.router.navigate([], {
        relativeTo: this.route,
        queryParams: { tab },
        queryParamsHandling: 'merge',
      });
    }
    this.revealTab(tab);
  }
  protected onTabKeydown(event: KeyboardEvent, currentIndex: number): void {
    const tabs = this.settingsTabs();
    let nextIndex: number;
    switch (event.key) {
      case 'ArrowRight':
        nextIndex = (currentIndex + 1) % tabs.length;
        break;
      case 'ArrowLeft':
        nextIndex = (currentIndex - 1 + tabs.length) % tabs.length;
        break;
      case 'Home':
        nextIndex = 0;
        break;
      case 'End':
        nextIndex = tabs.length - 1;
        break;
      default:
        return;
    }
    event.preventDefault();
    const nextTab = tabs[nextIndex]?.id ?? DEFAULT_SETTINGS_TAB;
    this.selectTab(nextTab, true);
  }
  private focusTabButton(tab: SettingsTab): void {
    document.getElementById(`settings-tab-${tab}`)?.focus();
  }
  private revealTab(tab: SettingsTab): void {
    document
      .getElementById(`settings-tab-${tab}`)
      ?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
  }
  protected load(): void {
    this.loading.set(true);
    this.error.set('');
    this.errorRef.set(null);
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
          this.setSectionError(this.error, this.errorRef, e);
          this.loading.set(false);
        },
      });
  }
  protected async addService(): Promise<void> {
    this.serviceForm.markAllAsTouched();
    if (this.serviceForm.invalid || this.savingService()) return;
    this.savingService.set(true);
    this.servicesError.set('');
    this.servicesErrorRef.set(null);
    this.clearSectionNotice('servicos');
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
      await firstValueFrom(
        original ? this.api.updateService(original, data) : this.api.createService(data),
      );
      this.services.reload(true);
      this.closeServiceForm();
      this.showSuccess(
        'servicos',
        original ? 'Serviço atualizado.' : 'Serviço criado. Já pode ser usado nas marcações.',
      );
    } catch (e) {
      this.setSectionError(this.servicesError, this.servicesErrorRef, e);
    } finally {
      this.savingService.set(false);
    }
  }
  protected async addPractitioner(): Promise<void> {
    if (this.session.user()?.organizationId && !this.editingPractitioner()) {
      this.practitionersError.set('Crie a conta em Funcionários e atribua acesso ao gabinete.');
      this.practitionersErrorRef.set(null);
      return;
    }
    this.practitionerForm.markAllAsTouched();
    if (this.practitionerForm.invalid || this.savingPractitioner()) return;
    this.savingPractitioner.set(true);
    this.practitionersError.set('');
    this.practitionersErrorRef.set(null);
    this.clearSectionNotice('equipa');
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
      this.editingPractitioner.set(null);
      this.showPractitionerForm.set(false);
      this.practitionerForm.reset();
      this.showSuccess(
        'equipa',
        original ? 'Profissional atualizado.' : 'Profissional criado. Já aparece na agenda.',
      );
    } catch (e) {
      this.setSectionError(this.practitionersError, this.practitionersErrorRef, e);
    } finally {
      this.savingPractitioner.set(false);
    }
  }
}
