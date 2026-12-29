import { whatsappContactUrl } from '../../core/contact-links';
import { HttpErrorResponse } from '@angular/common/http';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
  HostListener,
  inject,
  Injector,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { Temporal } from '@js-temporal/polyfill';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { Dialog } from '../../shared/dialog';
import { ListPages, paged } from '../../shared/paged';
import { LoadError } from '../../shared/load-error';
import { Pagination } from '../../shared/pagination';
import { UnsavedLeaveDialog } from '../../shared/unsaved-leave-dialog';
import { PatientPrivacy } from './patient-privacy';
import { Session } from '../../core/auth';
import {
  ClinicalRecord,
  CLINICAL_RECORD_TYPE_LABELS,
  Patient,
  PatientAppointmentHistoryItem,
  Sale,
} from '../../core/models';
import {
  addDays,
  dateLabel,
  dateTimeLabel,
  localDate,
  timeLabel,
  today,
} from '../../core/clinic-time';
import { euros } from '../../core/format';
import { errorMessage } from '../../core/errors';
import { Icon } from '../../shared/icon';
import { StatusBadge } from '../../shared/status-badge';
import { BookingEditor } from '../agenda/booking-editor';
import { AppointmentDetail } from '../agenda/appointment-detail';
import { PatientEditor } from './patient-editor';
import { ClinicalRecordEditor } from './clinical-record-editor';
import { PatientSessionPacks } from './patient-session-packs';
import { PatientSignatures } from './patient-signatures';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { PageHeader } from '../../shared/ui/page-header';
import { ToastService } from '../../shared/ui/toast';

@Component({
  selector: 'gf-patient-detail',
  imports: [
    PatientPrivacy,
    ListPages,
    LoadError,
    Pagination,
    RouterLink,
    Icon,
    StatusBadge,
    BookingEditor,
    AppointmentDetail,
    ClinicalRecordEditor,
    PatientEditor,
    PatientSessionPacks,
    PatientSignatures,
    Dialog,
    PageHeader,
    UnsavedLeaveDialog,
    ...UI_PRIMITIVES,
  ],
  templateUrl: './patient-detail.html',
  styleUrls: ['./patient-detail.css'],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PatientDetail {
  readonly id = input.required<string>();
  private readonly api = inject(ClinicApi);
  private readonly toast = inject(ToastService);
  protected readonly session = inject(Session);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly departure = new DraftDeparture();
  private readonly patientFormEditor = viewChild(PatientEditor);
  private readonly clinicalEditor = viewChild(ClinicalRecordEditor);
  private readonly bookingEditor = viewChild(BookingEditor);
  private readonly appointmentDetail = viewChild(AppointmentDetail);
  private readonly privacyPanel = viewChild(PatientPrivacy);
  private readonly packsPanel = viewChild(PatientSessionPacks);
  private readonly signaturesPanel = viewChild(PatientSignatures);

  protected readonly patient = signal<Patient | null>(null);
  protected readonly historyPage = signal(1);
  protected readonly historyTotal = signal(0);
  protected readonly historyPageSize = 20;
  protected readonly appointmentHistory = signal<PatientAppointmentHistoryItem[]>([]);
  protected readonly records = signal<ClinicalRecord[]>([]);
  protected readonly recordPages = paged(() => this.records());

  /** Clinical notes require the same roles as the API; reception must not even request them. */
  protected readonly canManageClinical = computed(() => {
    const roles = this.session.user()?.roles ?? [];
    return roles.includes('Admin') || roles.includes('Practitioner');
  });

  protected readonly canOpenCommunications = computed(
    () =>
      this.session.can('Communications.Manage') &&
      (this.session.hasModule?.('Communications') ?? false),
  );

  // Actions beyond «Marcar»: a single one stays visible; more fold into «Mais ações».
  protected readonly secondaryActions = computed(() => {
    if (!this.patient()) return 0;
    return (
      1 +
      (this.canManageClinical() ? 1 : 0) +
      (this.canArchive() || this.canReactivate() ? 1 : 0) +
      (this.canOpenCommunications() ? 1 : 0)
    );
  });
  protected readonly moreOpen = signal(false);
  private readonly injector = inject(Injector);
  private readonly moreTrigger = viewChild<ElementRef<HTMLButtonElement>>('moreTrigger');
  private readonly moreActions = viewChild<ElementRef<HTMLElement>>('moreActions');

  protected readonly activeTab = signal<'clinical' | 'appointments' | 'purchases'>(
    this.canManageClinical() ? 'clinical' : 'appointments',
  );
  protected readonly purchases = signal<Sale[]>([]);
  protected readonly purchasesLoading = signal(false);
  protected readonly purchasesError = signal('');
  protected readonly purchasePages = paged(() => this.purchases());
  protected readonly purchasesRefresh = signal(0);
  private purchasesPatientId: string | null = null;
  protected readonly patientLoading = signal(true);
  protected readonly loading = signal(true);
  protected readonly recordsLoading = signal(true);
  protected readonly error = signal('');
  protected readonly recordsError = signal('');
  protected readonly patientError = signal('');
  protected readonly patientNotFound = signal(false);

  protected readonly refresh = signal(0);
  protected readonly recordsRefresh = signal(0);
  protected readonly patientRefresh = signal(0);
  private lastPatientId: string | null = null;
  private patientGeneration = 0;
  private archiveSeq = 0;

  protected readonly archiveDialog = signal<'archive' | 'reactivate' | null>(null);
  protected readonly archiveBusy = signal(false);
  protected readonly archiveError = signal('');
  protected readonly archiveStale = signal(false);
  protected readonly archiveNotice = signal('');

  protected readonly canArchive = computed(() => {
    const p = this.patient();
    return this.session.isAdmin() && !!p && p.active && !p.isAnonymized;
  });
  protected readonly canReactivate = computed(() => {
    const p = this.patient();
    return this.session.isAdmin() && !!p && !p.active && p.isArchived === true && !p.isAnonymized;
  });

  protected readonly month = signal(today(this.session.timeZone()).slice(0, 7));
  protected readonly monthLabel = computed(() =>
    Temporal.PlainYearMonth.from(this.month())
      .toPlainDate({ day: 1 })
      .toLocaleString('pt-PT', { month: 'long', year: 'numeric' }),
  );

  protected readonly patientEditor = signal(false);

  hasUnsavedChanges(): boolean {
    return Boolean(
      this.patientFormEditor()?.hasUnsavedChanges() ||
      this.clinicalEditor()?.hasUnsavedChanges() ||
      this.bookingEditor()?.hasUnsavedChanges() ||
      this.appointmentDetail()?.hasUnsavedChanges() ||
      this.privacyPanel()?.hasUnsavedChanges() ||
      this.packsPanel()?.hasUnsavedChanges() ||
      this.signaturesPanel()?.hasUnsavedChanges(),
    );
  }

  requestLeaveConfirmation() {
    const booking = this.bookingEditor();
    if (booking?.hasUnsavedChanges()) return booking.requestLeaveConfirmation();
    const appointment = this.appointmentDetail();
    if (appointment?.hasUnsavedChanges()) return appointment.requestLeaveConfirmation();
    return this.departure.request();
  }

  protected patientSaved(patient: Patient): void {
    this.patient.set(patient);
    this.patientEditor.set(false);
  }
  protected readonly editor = signal(false);
  protected readonly recordEditor = signal(false);
  protected readonly editingRecord = signal<ClinicalRecord | null>(null);
  protected readonly detail = signal<string | null>(null);

  protected readonly dateLabel = dateLabel;
  protected readonly localDate = localDate;
  protected readonly timeLabel = timeLabel;
  protected readonly typeLabels = CLINICAL_RECORD_TYPE_LABELS;
  protected readonly bookingTime = `${addDays(today(this.session.timeZone()), 1)}T09:00`;

  protected readonly whatsappUrl = whatsappContactUrl;
  protected readonly skeletonCards = [1, 2, 3];

  constructor() {
    effect((onCleanup) => {
      const patientId = this.id();
      this.patientRefresh();
      const idChanged = this.lastPatientId !== patientId;
      this.lastPatientId = patientId;
      if (idChanged) {
        this.patientGeneration += 1;
        this.patientEditor.set(false);
        this.editor.set(false);
        this.recordEditor.set(false);
        this.editingRecord.set(null);
        this.detail.set(null);
        this.patient.set(null);
        this.patientNotFound.set(false);
        this.historyPage.set(1);
        this.moreOpen.set(false);
        this.archiveDialog.set(null);
        this.archiveError.set('');
        this.archiveStale.set(false);
        this.archiveNotice.set('');
        this.archiveBusy.set(false);
      }
      this.patientLoading.set(true);
      const sub = this.api.patient(patientId).subscribe({
        next: (p) => {
          this.patient.set(p);
          this.patientError.set('');
          this.patientNotFound.set(false);
          this.patientLoading.set(false);
        },
        error: (e) => {
          const notFound = e instanceof HttpErrorResponse && e.status === 404;
          this.patientNotFound.set(notFound);
          if (notFound) this.patient.set(null);
          this.patientError.set(errorMessage(e));
          this.patientLoading.set(false);
        },
      });
      onCleanup(() => sub.unsubscribe());
    });

    effect((onCleanup) => {
      this.refresh();
      this.loading.set(true);
      this.error.set('');
      const sub = this.api
        .patientAppointmentHistory(this.id(), this.historyPage(), this.historyPageSize)
        .subscribe({
          next: (res) => {
            this.appointmentHistory.set(res.items);
            this.historyTotal.set(res.totalCount);
            this.historyPage.set(res.page);
            this.loading.set(false);
          },
          error: (e) => {
            this.error.set(errorMessage(e));
            this.loading.set(false);
          },
        });
      onCleanup(() => sub.unsubscribe());
    });

    effect(() => {
      if (!this.canManageClinical() && this.activeTab() === 'clinical')
        this.activeTab.set('appointments');
    });

    effect((onCleanup) => {
      if (!this.canManageClinical()) {
        this.records.set([]);
        this.recordsError.set('');
        this.recordsLoading.set(false);
        return;
      }
      this.recordsRefresh();
      this.recordsLoading.set(true);
      this.recordsError.set('');
      const sub = this.api.clinicalTimeline(this.id()).subscribe({
        next: (items) => {
          this.records.set(items);
          this.recordsLoading.set(false);
        },
        error: (e) => {
          this.recordsError.set(errorMessage(e));
          this.recordsLoading.set(false);
        },
      });
      onCleanup(() => sub.unsubscribe());
    });

    effect((onCleanup) => {
      const patientId = this.id();
      const tab = this.activeTab();
      const canReadFinance = this.session.can('Finance.Read');
      this.purchasesRefresh();
      if (this.purchasesPatientId !== patientId) {
        this.purchases.set([]);
        this.purchasesError.set('');
        this.purchasesLoading.set(false);
        this.purchasesPatientId = null;
      }
      if (!canReadFinance || tab !== 'purchases') return;
      this.purchasesPatientId = patientId;
      this.purchasesLoading.set(true);
      this.purchasesError.set('');
      const sub = this.api.patientSales(patientId).subscribe({
        next: (items) => {
          this.purchases.set(items);
          this.purchasesLoading.set(false);
        },
        error: (e) => {
          this.purchasesError.set(errorMessage(e));
          this.purchasesLoading.set(false);
        },
      });
      onCleanup(() => sub.unsubscribe());
    });
  }

  protected moveHistory(page: number): void {
    if (
      !this.loading() &&
      page >= 1 &&
      page <= Math.max(1, Math.ceil(this.historyTotal() / this.historyPageSize))
    )
      this.historyPage.set(page);
  }

  protected move(direction: number): void {
    this.month.update((v) => Temporal.PlainYearMonth.from(v).add({ months: direction }).toString());
  }

  protected reload(): void {
    this.refresh.update((v) => v + 1);
  }

  protected reloadPatient(): void {
    this.patientLoading.set(true);
    this.patientRefresh.update((v) => v + 1);
  }

  protected patientAnonymized(patientId: string): void {
    if (patientId !== this.id()) return;
    const notice =
      'Cliente anonimizado. Os identificadores da ficha e as cópias nas mensagens foram removidos; o histórico clínico e financeiro mantém-se (notas clínicas e cópias de segurança anteriores exigem revisão própria).';
    this.patient.set(null);
    this.archiveDialog.set(null);
    this.archiveNotice.set(notice);
    this.toast.show(notice, { tone: 'success' });
    this.reloadPatient();
    this.reload();
  }

  protected toggleMoreActions(): void {
    this.moreOpen.update((open) => !open);
    if (!this.moreOpen()) return;
    afterNextRender(
      () => {
        if (this.moreOpen())
          this.moreActions()
            ?.nativeElement.querySelector<HTMLElement>('button:enabled, a[href]')
            ?.focus();
      },
      { injector: this.injector },
    );
  }

  protected onMoreActionsFocusOut(event: FocusEvent): void {
    const container = event.currentTarget as HTMLElement;
    if (this.moreOpen() && !container.contains(event.relatedTarget as Node | null))
      this.moreOpen.set(false);
  }

  @HostListener('document:click', ['$event'])
  protected onDocumentClick(event: MouseEvent): void {
    const target = event.target;
    if (this.moreOpen() && target instanceof Element && !target.closest('[data-more-actions]'))
      this.moreOpen.set(false);
  }

  @HostListener('document:keydown.escape')
  protected onEscapeKey(): void {
    if (!this.moreOpen()) return;
    // A native dialog owns Escape while open; collapsing the menu would fight it.
    if (typeof document !== 'undefined' && document.querySelector('dialog[open]')) return;
    this.moreOpen.set(false);
    this.moreTrigger()?.nativeElement.focus();
  }

  protected onTabKeydown(event: KeyboardEvent): void {
    const tabs: Array<'clinical' | 'appointments' | 'purchases'> = [];
    if (this.canManageClinical()) tabs.push('clinical');
    tabs.push('appointments');
    if (this.session.can('Finance.Read')) tabs.push('purchases');
    if (tabs.length < 2) return;
    const current = tabs.indexOf(this.activeTab());
    if (current < 0) return;
    let next = current;
    if (event.key === 'ArrowRight') next = (current + 1) % tabs.length;
    else if (event.key === 'ArrowLeft') next = (current - 1 + tabs.length) % tabs.length;
    else if (event.key === 'Home') next = 0;
    else if (event.key === 'End') next = tabs.length - 1;
    else return;
    event.preventDefault();
    const targetTab = tabs[next];
    this.activeTab.set(targetTab);
    document.getElementById(`tab-${targetTab}`)?.focus();
  }

  protected openArchiveDialog(mode: 'archive' | 'reactivate'): void {
    this.archiveError.set('');
    this.archiveStale.set(false);
    this.archiveDialog.set(mode);
  }

  protected closeArchiveDialog(): void {
    if (this.archiveBusy()) return;
    this.archiveDialog.set(null);
    this.archiveError.set('');
    this.archiveStale.set(false);
  }

  protected refreshAfterArchiveConflict(): void {
    this.archiveDialog.set(null);
    this.archiveError.set('');
    this.archiveStale.set(false);
    this.reloadPatient();
  }

  protected async confirmArchiveChange(): Promise<void> {
    const mode = this.archiveDialog();
    const current = this.patient();
    if (!mode || !current || this.archiveBusy()) return;
    const nextActive = mode === 'reactivate';
    const targetId = current.id;
    const generation = this.patientGeneration;
    const epoch = this.session.contextEpoch();
    const seq = ++this.archiveSeq;
    this.archiveBusy.set(true);
    this.archiveError.set('');
    this.archiveStale.set(false);
    try {
      const updated = await firstValueFrom(this.api.setPatientActive(current, nextActive));
      if (this.isActivePatient(targetId, generation, epoch)) {
        this.patient.set(updated);
        this.archiveDialog.set(null);
        this.archiveNotice.set(
          nextActive
            ? 'Cliente reativado. Pode voltar a registar marcações.'
            : 'Cliente arquivado. O histórico e as marcações existentes mantêm-se.',
        );
      } else if (
        !this.destroyRef.destroyed &&
        this.id() === targetId &&
        this.session.contextEpoch() === epoch
      ) {
        this.reloadPatient();
      }
    } catch (error) {
      if (this.isActivePatient(targetId, generation, epoch)) {
        if (error instanceof HttpErrorResponse && error.status === 412) {
          this.archiveStale.set(true);
        }
        this.archiveError.set(errorMessage(error));
      }
    } finally {
      if (!this.destroyRef.destroyed && seq === this.archiveSeq) this.archiveBusy.set(false);
    }
  }

  private isActivePatient(targetId: string, generation: number, epoch: number): boolean {
    return (
      !this.destroyRef.destroyed &&
      this.id() === targetId &&
      this.patientGeneration === generation &&
      this.session.contextEpoch() === epoch
    );
  }

  protected readonly euros = euros;

  protected openPurchases(): void {
    this.activeTab.set('purchases');
  }

  protected loadPurchases(): void {
    this.purchasesRefresh.update((v) => v + 1);
  }

  protected purchaseDate(instant: string): string {
    return dateTimeLabel(instant, this.session.timeZone());
  }

  protected reloadRecords(): void {
    this.recordsRefresh.update((v) => v + 1);
  }

  protected saved(): void {
    this.editor.set(false);
    this.reload();
  }

  protected openNewRecord(): void {
    this.editingRecord.set(null);
    this.recordEditor.set(true);
  }

  protected openEditRecord(record: ClinicalRecord): void {
    this.editingRecord.set(record);
    this.recordEditor.set(true);
  }

  protected recordSaved(): void {
    this.recordEditor.set(false);
    this.editingRecord.set(null);
    this.reloadRecords();
  }
}
