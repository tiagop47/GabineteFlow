import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { finalize, firstValueFrom } from 'rxjs';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { Workspace, CatalogType, Equipment } from '../../core/models';
import { errorDetails } from '../../core/errors';
import { Icon } from '../../shared/icon';
import { ErrorReference } from '../../shared/error-reference';
import { UnsavedLeaveDialog } from '../../shared/unsaved-leave-dialog';
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { ToastService } from '../../shared/ui/toast';
import { SettingsServicesSection } from './settings-services-section';
import { SettingsCatalogTypesSection } from './settings-catalog-types-section';
import { SettingsPractitionersSection } from './settings-practitioners-section';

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
    ErrorReference,
    RouterLink,
    PageHeader,
    UnsavedLeaveDialog,
    UI_PRIMITIVES,
    SettingsServicesSection,
    SettingsCatalogTypesSection,
    SettingsPractitionersSection,
  ],
  templateUrl: './settings.html',
  styleUrl: './settings.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Settings {
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly toast = inject(ToastService);
  private readonly api = inject(ClinicApi);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly session = inject(Session);
  protected readonly departure = new DraftDeparture();

  private readonly servicesSection = viewChild(SettingsServicesSection);
  private readonly catalogTypesSection = viewChild(SettingsCatalogTypesSection);
  private readonly practitionersSection = viewChild(SettingsPractitionersSection);

  protected readonly workspaceNotice = signal('');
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

  protected readonly workspace = signal<Workspace | null>(null);
  protected readonly savingWorkspace = signal(false);
  private workspaceSaveSeq = 0;
  protected readonly ticketPreset = signal('80');
  protected readonly loading = signal(true);
  protected readonly error = signal('');
  protected readonly errorRef = signal<string | null>(null);

  protected readonly types = signal<CatalogType[]>([]);
  protected readonly typesError = signal('');
  protected readonly typesErrorRef = signal<string | null>(null);

  protected readonly equipment = signal<Equipment[]>([]);
  protected readonly equipmentLoading = signal(true);
  protected readonly equipmentError = signal('');
  protected readonly equipmentErrorRef = signal<string | null>(null);

  protected readonly workspaceForm = inject(FormBuilder).nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    timeZone: ['Europe/Lisbon', Validators.required],
    ticketWidthMm: [
      80,
      [Validators.required, Validators.min(40), Validators.max(210), Validators.pattern(/^\d+$/)],
    ],
  });

  constructor() {
    this.load();
    this.loadTypes();
    this.loadEquipment();
    this.route.queryParamMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((params) => {
      this.activeTab.set(parseSettingsTab(params.get('tab')));
    });
  }

  hasUnsavedChanges(): boolean {
    return (
      this.workspaceForm.dirty ||
      (this.catalogTypesSection()?.hasUnsavedChanges() ?? false) ||
      (this.servicesSection()?.hasUnsavedChanges() ?? false) ||
      (this.practitionersSection()?.hasUnsavedChanges() ?? false)
    );
  }

  requestLeaveConfirmation() {
    return this.departure.request();
  }

  protected setTicketPreset(value: string): void {
    this.ticketPreset.set(value);
    const width = this.workspaceForm.controls.ticketWidthMm;
    if (value !== 'custom' && Number(value) !== width.value) {
      width.setValue(Number(value));
      width.markAsDirty();
    }
  }

  protected async saveWorkspace(): Promise<void> {
    const original = this.workspace();
    this.workspaceForm.markAllAsTouched();
    if (!original || this.workspaceForm.invalid || this.savingWorkspace()) return;
    const seq = ++this.workspaceSaveSeq;
    const startedClinicId = this.session.user()?.clinicId;
    const startedContextEpoch = this.session.contextEpoch();
    this.savingWorkspace.set(true);
    this.error.set('');
    this.errorRef.set(null);
    this.workspaceNotice.set('');
    try {
      const workspace = await firstValueFrom(
        this.api
          .updateWorkspace(this.workspaceForm.getRawValue(), original)
          .pipe(takeUntilDestroyed(this.destroyRef)),
        { defaultValue: undefined },
      );
      // A late answer belongs to the clinic that started the save; after a switch it
      // must not overwrite the new clinic's workspace, form, session or notices.
      if (!workspace || !this.isCurrentWorkspaceSave(seq, startedClinicId, startedContextEpoch)) {
        return;
      }
      this.workspace.set(workspace);
      this.resetWorkspace(workspace);
      this.session.user.update((user) =>
        user ? { ...user, clinicName: workspace.name, timeZone: workspace.timeZone } : null,
      );
      this.workspaceNotice.set('Espaço de trabalho guardado.');
      this.toast.show('Espaço de trabalho guardado.', { tone: 'success' });
    } catch (error) {
      if (!this.isCurrentWorkspaceSave(seq, startedClinicId, startedContextEpoch)) return;
      this.setSectionError(this.error, this.errorRef, error);
    } finally {
      if (!this.destroyRef.destroyed && seq === this.workspaceSaveSeq) {
        this.savingWorkspace.set(false);
      }
    }
  }

  private isCurrentWorkspaceSave(
    seq: number,
    clinicId: string | undefined,
    contextEpoch: number,
  ): boolean {
    return (
      !this.destroyRef.destroyed &&
      seq === this.workspaceSaveSeq &&
      this.session.contextEpoch() === contextEpoch &&
      this.session.user()?.clinicId === clinicId
    );
  }

  protected loadTypes(): void {
    this.typesError.set('');
    this.typesErrorRef.set(null);
    this.api
      .catalogTypes()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (types) => this.types.set(types),
        error: (error) => this.setSectionError(this.typesError, this.typesErrorRef, error),
      });
  }

  protected appendCatalogType(created: CatalogType): void {
    this.typesError.set('');
    this.types.update((current) => [...current, created]);
  }

  protected loadEquipment(): void {
    this.equipmentLoading.set(true);
    this.equipmentError.set('');
    this.equipmentErrorRef.set(null);
    this.api
      .equipment()
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.equipmentLoading.set(false)),
      )
      .subscribe({
        next: (items) => this.equipment.set(items),
        error: (error) => this.setSectionError(this.equipmentError, this.equipmentErrorRef, error),
      });
  }

  protected equipmentStateBadge(item: Equipment): {
    label: string;
    tone: 'neutral' | 'warning' | 'success';
  } {
    if (!item.active) return { label: 'Inativa', tone: 'neutral' };
    return item.inMaintenance
      ? { label: 'Em manutenção', tone: 'warning' }
      : { label: 'Ativa', tone: 'success' };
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
        error: (error) => {
          this.setSectionError(this.error, this.errorRef, error);
          this.loading.set(false);
        },
      });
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

  private focusTabButton(tab: SettingsTab): void {
    document.getElementById(`settings-tab-${tab}`)?.focus();
  }

  private revealTab(tab: SettingsTab): void {
    document
      .getElementById(`settings-tab-${tab}`)
      ?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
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
}
