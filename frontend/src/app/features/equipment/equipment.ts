import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { DecimalPipe } from '@angular/common';
import { Subscription, firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { errorDetails } from '../../core/errors';
import {
  Equipment,
  EquipmentUtilizationItem,
  EquipmentUtilizationPeriod,
  EquipmentUtilizationReport,
} from '../../core/models';
import { dateLabel, instantDateLabel, timeLabel } from '../../core/clinic-time';
import { ErrorReference } from '../../shared/error-reference';
import { Icon } from '../../shared/icon';
import { LoadError } from '../../shared/load-error';
import { UnsavedLeaveDialog } from '../../shared/unsaved-leave-dialog';
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { ToastService } from '../../shared/ui/toast';
import { OnlineBookingPhotoEditor } from '../online-booking/online-booking-photo-editor';

type EquipmentState = 'active' | 'maintenance' | 'inactive';
type BadgeTone = 'neutral' | 'success' | 'warning' | 'danger' | 'info';

const PERIOD_OPTIONS: { value: EquipmentUtilizationPeriod; label: string }[] = [
  { value: '7d', label: 'Últimos 7 dias' },
  { value: '30d', label: 'Últimos 30 dias' },
  { value: 'month', label: 'Mês atual' },
];

const STATE_OPTIONS: { value: EquipmentState; label: string }[] = [
  { value: 'active', label: 'Ativa' },
  { value: 'maintenance', label: 'Em manutenção' },
  { value: 'inactive', label: 'Inativa' },
];

// POST cannot create an inactive machine, so creation only offers states it supports atomically.
const CREATE_STATE_OPTIONS = STATE_OPTIONS.filter((option) => option.value !== 'inactive');

@Component({
  selector: 'gf-equipment',
  imports: [
    ReactiveFormsModule,
    DecimalPipe,
    ErrorReference,
    Icon,
    LoadError,
    PageHeader,
    UI_PRIMITIVES,
    OnlineBookingPhotoEditor,
    UnsavedLeaveDialog,
  ],
  templateUrl: './equipment.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class EquipmentPage {
  private readonly api = inject(ClinicApi);
  protected readonly session = inject(Session);
  private readonly toast = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly fb = inject(FormBuilder);
  protected readonly departure = new DraftDeparture();
  private readonly photoEditor = viewChild(OnlineBookingPhotoEditor);

  protected readonly periodOptions = PERIOD_OPTIONS;
  protected readonly stateOptions = computed(() =>
    this.editing() ? STATE_OPTIONS : CREATE_STATE_OPTIONS,
  );
  protected readonly submitLabel = computed(() =>
    this.saving()
      ? this.editing()
        ? 'A guardar…'
        : 'A adicionar…'
      : this.editing()
        ? 'Guardar máquina'
        : 'Adicionar máquina',
  );

  protected readonly report = signal<EquipmentUtilizationReport | null>(null);
  protected readonly period = signal<EquipmentUtilizationPeriod>('30d');
  protected readonly showingStalePeriod = computed(() => {
    const current = this.report();
    return current !== null && current.period !== this.period();
  });
  protected readonly loading = signal(true);
  protected readonly refreshing = signal(false);
  protected readonly error = signal('');
  protected readonly errorRef = signal<string | null>(null);
  protected readonly canManagePhotos = computed(
    () => this.session.isAdmin() && this.session.hasModule('OnlineBooking'),
  );
  protected readonly photoEquipment = signal<EquipmentUtilizationItem | null>(null);
  protected readonly photoPreviews = signal<Record<string, string | null>>({});

  protected readonly formOpen = signal(false);
  protected readonly editing = signal<EquipmentUtilizationItem | null>(null);
  protected readonly saving = signal(false);
  protected readonly formError = signal('');
  protected readonly formErrorRef = signal<string | null>(null);
  protected readonly deactivationConfirm = signal(false);
  // Bumped whenever the form is opened/closed so a late save cannot close a newer draft.
  private formSession = 0;

  protected readonly form = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    state: ['active' as EquipmentState, Validators.required],
    published: [false],
    publicDescription: ['', [Validators.maxLength(300)]],
    cleanupMinutes: [
      0,
      [Validators.required, Validators.min(0), Validators.max(60), Validators.pattern(/^\d+$/)],
    ],
  });

  private requestId = 0;
  private loadSubscription: Subscription | null = null;

  constructor() {
    this.load();
    // «Mostrar na página pública» só faz sentido com o equipamento ativo.
    this.form.controls.state.valueChanges
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((state) => {
        const published = this.form.controls.published;
        if (state === 'inactive') {
          if (published.enabled) published.disable({ emitEvent: false });
          // The preference stays in the control: reactivating restores it, and the
          // payload normalizes published to false while the state is inactive.
        } else {
          if (published.disabled) published.enable({ emitEvent: false });
          this.deactivationConfirm.set(false);
        }
      });
  }

  protected load(silent = false): void {
    const request = ++this.requestId;
    if (silent) this.refreshing.set(true);
    else {
      this.loading.set(true);
      this.error.set('');
      this.errorRef.set(null);
    }
    // A newer load supersedes this one: unsubscribe so the stale HTTP request is cancelled.
    this.loadSubscription?.unsubscribe();
    this.loadSubscription = this.api
      .equipmentUtilization(this.period())
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (report) => {
          if (request !== this.requestId) return;
          this.report.set(report);
          this.error.set('');
          this.errorRef.set(null);
          this.loading.set(false);
          this.refreshing.set(false);
        },
        error: (e) => {
          if (request !== this.requestId) return;
          const details = errorDetails(e);
          this.error.set(details.message);
          this.errorRef.set(details.reference);
          this.loading.set(false);
          this.refreshing.set(false);
        },
      });
  }

  protected periodLabel(period: EquipmentUtilizationPeriod): string {
    return PERIOD_OPTIONS.find((option) => option.value === period)?.label ?? period;
  }

  protected retry(): void {
    // Silent when cards are already rendered so the retry does not replace them with skeletons.
    this.load(this.report() !== null);
  }

  protected photoSaved(id: string, pngBase64: string | null): void {
    this.photoPreviews.update((previews) => ({
      ...previews,
      [id]: pngBase64 ? 'data:image/png;base64,' + pngBase64 : null,
    }));
    this.toast.show('Fotografia da máquina guardada.', { tone: 'success' });
  }

  protected setPeriod(period: EquipmentUtilizationPeriod): void {
    if (this.period() === period) return;
    this.period.set(period);
    // Silent reload: keep the current cards while the new period arrives.
    this.load(true);
  }

  protected stateBadge(item: EquipmentUtilizationItem): { label: string; tone: BadgeTone } {
    if (!item.active) return { label: 'Inativa', tone: 'neutral' };
    return item.inMaintenance
      ? { label: 'Em manutenção', tone: 'warning' }
      : { label: 'Ativa', tone: 'success' };
  }

  protected clampedPercent(percent: number): number {
    return Math.min(100, Math.max(0, percent));
  }

  protected maintenanceWarning(item: EquipmentUtilizationItem): string {
    return item.futureScheduledCount === 1
      ? 'Existe 1 marcação futura associada a esta máquina em manutenção.'
      : `Existem ${item.futureScheduledCount} marcações futuras associadas a esta máquina em manutenção.`;
  }

  protected nextAppointmentLabel(item: EquipmentUtilizationItem): string {
    if (!item.nextAppointmentStartsAtUtc) return 'Sem marcações futuras';
    const zone = this.report()?.timeZone ?? this.session.timeZone();
    const instant = item.nextAppointmentStartsAtUtc;
    return `${instantDateLabel(instant, zone)} às ${timeLabel(instant, zone)}`;
  }

  protected rangeLabel(): string {
    const report = this.report();
    if (!report) return '';
    return `${dateLabel(report.fromDate, true)} – ${dateLabel(report.toDate, true)}`;
  }

  hasUnsavedChanges(): boolean {
    return (
      (this.formOpen() && this.form.dirty) || (this.photoEditor()?.hasUnsavedChanges() ?? false)
    );
  }

  requestLeaveConfirmation() {
    return this.departure.request();
  }

  protected openCreate(): void {
    if (this.saving()) return;
    this.formSession++;
    this.editing.set(null);
    this.formError.set('');
    this.deactivationConfirm.set(false);
    this.form.reset({
      name: '',
      state: 'active',
      published: false,
      publicDescription: '',
      cleanupMinutes: 0,
    });
    this.formOpen.set(true);
  }

  protected edit(item: EquipmentUtilizationItem): void {
    if (this.saving()) return;
    this.formSession++;
    this.editing.set(item);
    this.formError.set('');
    this.deactivationConfirm.set(false);
    this.form.reset({
      name: item.name,
      state: !item.active ? 'inactive' : item.inMaintenance ? 'maintenance' : 'active',
      published: item.published,
      publicDescription: item.publicDescription ?? '',
      cleanupMinutes: item.cleanupMinutes ?? 0,
    });
    this.formOpen.set(true);
  }

  protected cancelForm(): void {
    this.formSession++;
    this.formOpen.set(false);
    this.editing.set(null);
    this.form.reset({
      name: '',
      state: 'active',
      published: false,
      publicDescription: '',
      cleanupMinutes: 0,
    });
    this.formError.set('');
    this.deactivationConfirm.set(false);
  }

  protected confirmDeactivation(): void {
    void this.save(true);
  }

  protected async save(confirmedDeactivation = false): Promise<void> {
    this.form.markAllAsTouched();
    if (this.form.invalid || this.saving()) return;
    const raw = this.form.getRawValue();
    const original = this.editing();
    const session = this.formSession;
    // Deactivating hides the machine from the public page: only the destructive
    // confirmation button passes confirmedDeactivation, so plain submits stop here.
    if (original?.active && raw.state === 'inactive' && !confirmedDeactivation) {
      this.deactivationConfirm.set(true);
      return;
    }
    const active = raw.state !== 'inactive';
    const value = {
      name: raw.name,
      active,
      // The 3-state selector makes active=false && inMaintenance=true impossible.
      inMaintenance: raw.state === 'maintenance',
      // An inactive machine is never published, whatever the stored preference says.
      published: active ? raw.published : false,
      publicDescription: raw.publicDescription.trim() || null,
      cleanupMinutes: raw.cleanupMinutes,
    };
    this.saving.set(true);
    this.formError.set('');
    this.formErrorRef.set(null);
    try {
      await this.persist(value, original);
      // A newer form opened meanwhile owns the screen: only close the draft that saved.
      if (session === this.formSession) this.cancelForm();
      this.toast.show(original ? `«${value.name}» guardada.` : `«${value.name}» criada.`, {
        tone: 'success',
      });
      this.load(true);
    } catch (e) {
      const details = errorDetails(e);
      this.formError.set(details.message);
      this.formErrorRef.set(details.reference);
    } finally {
      this.saving.set(false);
    }
  }

  private async persist(
    value: {
      name: string;
      active: boolean;
      inMaintenance: boolean;
      published?: boolean;
      publicDescription?: string | null;
      cleanupMinutes?: number;
    },
    original: EquipmentUtilizationItem | null,
  ): Promise<Equipment> {
    // Creation only offers active/maintenance, both accepted by the atomic POST.
    return firstValueFrom(this.api.saveEquipment(value, original));
  }
}
