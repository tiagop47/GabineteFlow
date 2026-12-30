import { Location } from '@angular/common';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
  inject,
  Injector,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router } from '@angular/router';
import { of } from 'rxjs';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { ToastService } from '../../shared/ui/toast';
import { Session } from '../../core/auth';
import { PaymentMethod, PAYMENT_METHOD_OPTIONS } from '../../core/models';
import { dateLabel, dateTimeLabel, localDate, localInput, timeLabel } from '../../core/clinic-time';
import { euros } from '../../core/format';
import { Dialog } from '../../shared/dialog';
import { StatusBadge } from '../../shared/status-badge';
import { ThermalTicket } from '../../domain/thermal-ticket';
import { OwnClinicalRecords } from './own-clinical-records';
import { AppointmentPreIntake } from './appointment-pre-intake';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { Icon } from '../../shared/icon';
import { WhatsappContact } from '../../shared/whatsapp-contact';
import { focusFirstInvalidField, resolveAppointmentStart } from './appointment-form-validation';
import { AppointmentAction as Action } from './appointment-detail-helpers';
import { AppointmentDetailStore } from './appointment-detail.store';

@Component({
  selector: 'gf-appointment-detail',
  providers: [AppointmentDetailStore],
  imports: [
    Dialog,
    StatusBadge,
    ReactiveFormsModule,
    ThermalTicket,
    OwnClinicalRecords,
    AppointmentPreIntake,
    WhatsappContact,
    Icon,
    ...UI_PRIMITIVES,
  ],
  templateUrl: './appointment-detail.html',
  styleUrl: './appointment-detail.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    '(document:click)': 'dismissMoreActions($event)',
    '(keydown.escape)': 'escapeMoreActions($event)',
  },
})
export class AppointmentDetail {
  readonly id = input.required<string>();
  readonly closed = output<void>();
  readonly changed = output<void>();

  private readonly store = inject(AppointmentDetailStore);
  private readonly router = inject(Router);
  private readonly location = inject(Location);
  private readonly destroyRef = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly toast = inject(ToastService);
  protected readonly session = inject(Session);

  private readonly validationForm = viewChild<ElementRef<HTMLFormElement>>('validationForm');
  private readonly confirmationBack = viewChild<ElementRef<HTMLButtonElement>>('confirmationBack');
  private readonly errorMessageElement = viewChild<ElementRef<HTMLElement>>('errorMessageElement');
  private readonly detailHeading = viewChild<ElementRef<HTMLHeadingElement>>('detailHeading');
  private readonly moreTrigger = viewChild<ElementRef<HTMLButtonElement>>('moreTrigger');
  private readonly moreActions = viewChild<ElementRef<HTMLElement>>('moreActions');

  // Store state projections for template bindings
  protected readonly announcement = this.store.announcement;
  protected readonly data = this.store.data;
  protected readonly loading = this.store.loading;
  protected readonly busy = this.store.busy;
  protected readonly error = this.store.error;
  protected readonly notice = this.store.notice;
  protected readonly noticeText = this.store.noticeText;
  protected readonly noticeLinks = this.store.noticeLinks;
  protected readonly practitioners = this.store.practitioners;
  protected readonly practitionersLoading = this.store.practitionersLoading;
  protected readonly practitionersError = this.store.practitionersError;
  protected readonly canChoosePractitioner = this.store.canChoosePractitioner;
  protected readonly practitionerOptions = this.store.practitionerOptions;
  protected readonly rescheduleConflict = this.store.rescheduleConflict;
  protected readonly refresh = this.store.refresh;
  protected readonly rescheduling = this.store.rescheduling;
  protected readonly confirming = this.store.confirming;
  protected readonly paying = this.store.paying;
  protected readonly hasUncertainPayment = this.store.hasUncertainPayment;
  protected readonly paymentTicket = this.store.paymentTicket;
  protected readonly packs = this.store.packs;
  protected readonly selectedPackId = this.store.selectedPackId;
  protected readonly settlePackResult = this.store.settlePackResult;
  protected readonly packStatus = this.store.packStatus;
  protected readonly whatsappConfirmationUrl = this.store.whatsappConfirmationUrl;
  protected readonly canViewClinicalPreIntake = this.store.canViewClinicalPreIntake;
  protected readonly canSettleWithPack = this.store.canSettleWithPack;
  protected readonly paymentBlockedByPack = this.store.paymentBlockedByPack;
  protected readonly eligiblePacks = this.store.eligiblePacks;
  protected readonly selectedEligiblePack = this.store.selectedEligiblePack;

  protected readonly patientHref = computed(() => {
    const patientId = this.data()?.appointment.patientId;
    return patientId
      ? this.location.prepareExternalUrl(
          this.router.serializeUrl(this.router.createUrlTree(['/pacientes', patientId])),
        )
      : null;
  });

  protected readonly moreOpen = signal(false);
  protected readonly confirmDiscard = signal(false);
  private readonly departure = new DraftDeparture();
  private patientAfterDiscard: string | null = null;

  protected readonly paymentMethodOptions = PAYMENT_METHOD_OPTIONS;
  protected readonly euros = euros;
  protected readonly dateLabel = dateLabel;
  protected readonly dateTimeLabel = dateTimeLabel;
  protected readonly localDate = localDate;
  protected readonly timeLabel = timeLabel;
  protected readonly actionNames: Record<Action, string> = {
    confirm: 'Confirmar presença',
    complete: 'Concluir marcação',
    cancel: 'Cancelar marcação',
    'no-show': 'Registar falta',
  };
  protected readonly xdLabels: Record<string, string> = {
    NotLinked: 'Cliente ainda sem ligação ao XD.',
    Available: 'Cliente XD verificado.',
    Inactive: 'O cliente está inativo no XD.',
    Missing: 'Cliente não encontrado no XD.',
    Unavailable: 'XD indisponível. A marcação continua acessível.',
    NotConfigured: 'A ligação XD ainda não foi configurada.',
    ConnectionMismatch: 'A ligação XD precisa de revisão.',
    IdentityMismatch: 'A identificação XD precisa de revisão.',
  };

  protected readonly form = inject(FormBuilder).nonNullable.group({
    startsAt: ['', Validators.required],
    durationMinutes: [45, [Validators.required, Validators.min(5), Validators.max(480)]],
    practitionerId: [''],
  });
  protected readonly paymentForm = inject(FormBuilder).nonNullable.group({
    amount: [0, [Validators.required, Validators.min(0.01)]],
    method: ['Cash' as PaymentMethod, Validators.required],
    notes: [''],
  });

  constructor() {
    effect((onCleanup) => {
      const id = this.id();
      this.refresh();
      const cleanup = this.store.loadAppointment(id, {
        onLoaded: (data, hadConflict) => {
          if (!hadConflict) {
            this.form.patchValue({
              startsAt: localInput(data.appointment.startsAt, this.session.timeZone()),
              durationMinutes: Math.round(
                (Date.parse(data.appointment.endsAt) - Date.parse(data.appointment.startsAt)) /
                  60000,
              ),
              practitionerId: data.appointment.practitionerId,
            });
          }
        },
        onError: () => this.focusError(),
      });
      onCleanup(cleanup);
    });
    effect((onCleanup) => {
      this.id();
      const patientId = this.store.packPatientId();
      this.refresh();
      this.store.packRefresh();
      onCleanup(this.store.loadPatientPacks(patientId));
    });
  }

  protected toggleMoreActions(): void {
    this.moreOpen.update((open) => !open);
    if (!this.moreOpen()) return;
    afterNextRender(
      () => {
        if (this.moreOpen())
          this.moreActions()?.nativeElement.querySelector<HTMLElement>('button:enabled')?.focus();
      },
      { injector: this.injector },
    );
  }

  protected dismissMoreActions(event: Event): void {
    if (!(event.target instanceof Element) || !event.target.closest('[data-appointment-more]'))
      this.moreOpen.set(false);
  }

  protected leaveMoreActions(event: FocusEvent): void {
    if (!(event.currentTarget as HTMLElement).contains(event.relatedTarget as Node | null))
      this.moreOpen.set(false);
  }

  protected escapeMoreActions(event: Event): void {
    if (!this.moreOpen()) return;
    event.preventDefault();
    event.stopPropagation();
    this.moreOpen.set(false);
    this.moreTrigger()?.nativeElement.focus();
  }

  protected retryPacks(): void {
    this.store.retryPacks();
  }

  protected chargeWithoutPack(): void {
    if (this.packStatus() !== 'failed' || this.busy() || !this.session.can('Finance.Read')) return;
    this.store.acceptedPackReadFailure.set(true);
    this.startPayment();
  }

  started(): boolean {
    return this.store.started();
  }

  endsEarly(): boolean {
    return this.store.endsEarly();
  }

  reload(): void {
    this.store.reload();
  }

  protected startConfirmation(action: Action): void {
    if (this.busy()) return;
    this.confirming.set(action);
    afterNextRender(() => this.confirmationBack()?.nativeElement.focus(), {
      injector: this.injector,
    });
  }

  private focusError(): void {
    if (this.destroyRef.destroyed) return;
    afterNextRender(() => this.errorMessageElement()?.nativeElement.focus(), {
      injector: this.injector,
    });
  }

  private announceChange(message: string): void {
    this.announcement.set(message);
    afterNextRender(() => this.detailHeading()?.nativeElement.focus(), { injector: this.injector });
  }

  protected startReschedule(): void {
    if (this.busy()) return;
    this.rescheduling.set(true);
    this.store.ensurePractitionersLoaded();
  }

  protected retryPractitioners(): void {
    this.store.retryPractitioners();
  }

  async recordAttendance(state: 'Expected' | 'Arrived' | 'InService'): Promise<void> {
    const result = await this.store.recordAttendance(state, (msg) => this.announceChange(msg));
    if (result.ok) {
      this.changed.emit();
    } else if (result.error) {
      this.focusError();
    }
  }

  async action(action: Action): Promise<void> {
    const result = await this.store.executeAction(action, (msg) => this.announceChange(msg));
    if (result.ok) {
      this.changed.emit();
    } else if (result.error) {
      this.focusError();
    }
  }

  async reschedule(confirmConflict = false): Promise<void> {
    const current = this.data()?.appointment;
    this.form.markAllAsTouched();
    if (!this.store.canSubmitReschedule(current, confirmConflict)) return;
    if (this.form.invalid) {
      focusFirstInvalidField(this.validationForm()?.nativeElement, this.injector);
      return;
    }
    const start = resolveAppointmentStart(this.form.controls.startsAt, this.session.timeZone());
    if (!start) {
      focusFirstInvalidField(this.validationForm()?.nativeElement, this.injector);
      return;
    }
    const { durationMinutes, practitionerId } = this.form.getRawValue();
    const result = await this.store.executeReschedule(
      current,
      start,
      durationMinutes,
      practitionerId,
      (msg) => this.announceChange(msg),
    );
    if (result.changed) {
      this.changed.emit();
    } else if (result.error) {
      this.focusError();
    }
  }

  startPayment(): void {
    if (!this.session.can('Finance.Read') || this.paymentBlockedByPack()) return;
    const appt = this.data()?.appointment;
    if (!appt || this.data()?.payment || appt.paymentRecorded || this.busy()) return;
    if (appt.expectedPrice === 0) {
      void this.settleFree();
      return;
    }
    if (!this.hasUncertainPayment()) {
      this.paymentForm.patchValue({
        amount: appt.expectedPrice ?? 0,
        method: 'Cash',
        notes: `Marcação: ${appt.serviceName}`,
      });
    }
    this.paying.set(true);
  }

  async settleFree(): Promise<void> {
    const result = await this.store.settleFree();
    if (result.ok) this.changed.emit();
    else if (result.error) this.focusError();
  }

  settleWithPack(): void {
    this.store.settleWithPack({
      onChanged: () => this.changed.emit(),
      onError: () => this.focusError(),
    });
  }

  async authorizeClinicalAccess(): Promise<void> {
    const result = await this.store.authorizeClinicalAccess();
    if (result.ok) this.changed.emit();
    else if (result.error) this.focusError();
  }

  cancelPayment(): void {
    this.paying.set(false);
  }

  protected openPatient(event: MouseEvent, patientId: string): void {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) {
      return;
    }
    event.preventDefault();
    this.requestClose(patientId);
  }

  hasUnsavedChanges(): boolean {
    const rescheduleDraft = this.rescheduling() && this.form.dirty;
    const paymentDraft = this.hasUncertainPayment() || (this.paying() && this.paymentForm.dirty);
    return this.busy() || rescheduleDraft || paymentDraft;
  }

  requestLeaveConfirmation() {
    if (this.busy()) {
      this.toast.show('Aguarde o fim da gravação', { duration: 4000 });
      return of(false);
    }
    this.patientAfterDiscard = null;
    this.confirmDiscard.set(true);
    return this.departure.request(() => this.confirmDiscard.set(false));
  }

  protected requestClose(patientId: string | null = null): void {
    if (this.busy()) return;
    if (this.hasUnsavedChanges()) {
      this.patientAfterDiscard = patientId;
      this.confirmDiscard.set(true);
      return;
    }
    this.closeDetail(patientId);
  }

  protected dismissDiscard(): void {
    this.departure.answer(false);
    this.patientAfterDiscard = null;
    this.confirmDiscard.set(false);
  }

  protected discardAndClose(): void {
    if (this.busy()) return;
    if (this.departure.pending()) {
      this.confirmDiscard.set(false);
      this.departure.answer(true);
      return;
    }
    const patientId = this.patientAfterDiscard;
    this.dismissDiscard();
    this.closeDetail(patientId);
  }

  private closeDetail(patientId: string | null): void {
    this.closed.emit();
    if (patientId) void this.router.navigate(['/pacientes', patientId]);
  }

  async submitPayment(): Promise<void> {
    this.paymentForm.markAllAsTouched();
    if (!this.store.canSubmitPayment()) return;
    if (this.paymentForm.invalid) {
      focusFirstInvalidField(this.validationForm()?.nativeElement, this.injector);
      return;
    }
    const result = await this.store.submitPayment(this.paymentForm.getRawValue());
    if (result.changed) this.changed.emit();
    if (result.focusError) this.focusError();
  }

  closePaymentTicket(): void {
    this.store.closePaymentTicket();
  }

  reprintPayment(): void {
    this.store.reprintPayment();
  }
}
