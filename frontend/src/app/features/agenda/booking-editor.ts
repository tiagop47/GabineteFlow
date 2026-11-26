import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  computed,
  inject,
  Injector,
  input,
  OnInit,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { FormBuilder, FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { catchError, firstValueFrom, forkJoin, of, startWith, switchMap, timer } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { Booking, Patient, Practitioner, Service } from '../../core/models';
import { errorMessage } from '../../core/errors';
import { dateLabel, euros } from '../../core/clinic-time';
import { Dialog } from '../../shared/dialog';
import { Icon } from '../../shared/icon';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { PatientEditor } from '../patients/patient-editor';
import { focusFirstInvalidField, resolveAppointmentStart } from './appointment-form-validation';

@Component({
  selector: 'gf-booking-editor',
  imports: [ReactiveFormsModule, Dialog, Icon, RouterLink, PatientEditor, ...UI_PRIMITIVES],
  templateUrl: './booking-editor.html',
  styles:
    '.form-actions{position:sticky;bottom:calc(var(--dialog-padding) * -1);z-index:1;margin-bottom:calc(var(--dialog-padding) * -1);background:var(--color-surface);padding-block:16px var(--dialog-padding)}',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class BookingEditor implements OnInit {
  readonly local = input.required<string>();
  readonly initialPatient = input<Patient>();
  readonly initialPractitioner = input<string>('');
  readonly initialService = input<string>('');
  readonly closed = output<void>();
  readonly saved = output<void>();
  private readonly api = inject(ClinicApi);
  protected readonly session = inject(Session);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly services = signal<Service[]>([]);
  protected readonly practitioners = signal<Practitioner[]>([]);
  protected readonly patients = signal<Patient[]>([]);
  protected readonly selected = signal<Patient | null>(null);
  protected readonly patientRequired = signal(false);
  protected readonly creatingPatient = signal(false);
  protected readonly busy = signal(false);
  protected readonly loading = signal(true);
  protected readonly catalogError = signal('');
  protected readonly error = signal('');
  protected readonly searchError = signal('');
  protected readonly searching = signal(true);
  protected readonly confirmDiscard = signal(false);
  protected readonly moreOptionsOpen = signal(false);
  protected readonly euros = euros;
  private readonly injector = inject(Injector);
  private readonly searchField = viewChild<ElementRef<HTMLInputElement>>('searchField');
  private readonly validationForm = viewChild<ElementRef<HTMLFormElement>>('validationForm');
  private readonly continueButton = viewChild<ElementRef<HTMLButtonElement>>('continueButton');
  private previousFocus: HTMLElement | null = null;
  protected readonly search = new FormControl('', { nonNullable: true });
  protected readonly form = inject(FormBuilder).nonNullable.group({
    serviceId: ['', Validators.required],
    practitionerId: ['', Validators.required],
    startsAt: ['', Validators.required],
    durationMinutes: [45, [Validators.required, Validators.min(5), Validators.max(480)]],
    expectedPrice: [0, [Validators.required, Validators.min(0), Validators.max(999999.99)]],
    administrativeNotes: ['', Validators.maxLength(1000)],
  });
  private readonly startsAtValue = toSignal(this.form.controls.startsAt.valueChanges, {
    initialValue: this.form.controls.startsAt.value,
  });
  private readonly practitionerValue = toSignal(this.form.controls.practitionerId.valueChanges, {
    initialValue: this.form.controls.practitionerId.value,
  });
  private readonly serviceIdValue = toSignal(this.form.controls.serviceId.valueChanges, {
    initialValue: this.form.controls.serviceId.value,
  });
  private readonly durationValue = toSignal(this.form.controls.durationMinutes.valueChanges, {
    initialValue: this.form.controls.durationMinutes.value,
  });
  private readonly priceValue = toSignal(this.form.controls.expectedPrice.valueChanges, {
    initialValue: this.form.controls.expectedPrice.value,
  });
  protected readonly selectedService = computed(
    () => this.services().find((s) => s.id === this.serviceIdValue()) ?? null,
  );
  protected readonly optionsSummary = computed(() => {
    const minutes = this.durationValue();
    const price = this.priceValue();
    return `${minutes} min · ${euros(price)}`;
  });
  /** Overtime guidance only appears when the chosen time is outside typical clinic hours (08:00–20:00). */
  protected readonly isOutsideHours = computed(() => {
    const local = this.startsAtValue();
    if (!/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}/.test(local)) return false;
    const hour = Number(local.slice(11, 13));
    return hour < 8 || hour >= 20;
  });
  /** The slot being booked, kept in sync with the form so the header never shows stale context. */
  protected readonly slotSummary = computed(() => {
    const local = this.startsAtValue();
    if (!/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}/.test(local)) return '';
    const when = `${dateLabel(local.slice(0, 10), true)} · ${local.slice(11, 16)}`;
    const person = this.practitioners().find((p) => p.id === this.practitionerValue());
    return person ? `${when} · ${person.name}` : when;
  });
  private lastBody = '';
  private key = crypto.randomUUID();
  protected changePatient(): void {
    this.patientRequired.set(false);
    this.selected.set(null);
    this.search.setValue('');
    afterNextRender(() => this.searchField()?.nativeElement.focus(), { injector: this.injector });
  }
  protected requestClose(): void {
    if (
      this.form.dirty ||
      this.selected()?.id !== this.initialPatient()?.id ||
      this.search.value.trim()
    ) {
      this.previousFocus =
        document.activeElement instanceof HTMLElement ? document.activeElement : null;
      this.confirmDiscard.set(true);
      afterNextRender(() => this.continueButton()?.nativeElement.focus(), {
        injector: this.injector,
      });
    } else {
      this.closed.emit();
    }
  }
  protected continueEditing(): void {
    this.confirmDiscard.set(false);
    afterNextRender(() => this.previousFocus?.focus(), { injector: this.injector });
  }
  protected retrySearch(): void {
    this.search.setValue(this.search.value);
  }
  protected newPatientName(): string {
    if (this.selected()) return '';
    const query = this.search.value.trim();
    return /\p{L}/u.test(query) ? query : '';
  }
  protected patientCreated(patient: Patient): void {
    this.selected.set(patient);
    this.error.set('');
    this.creatingPatient.set(false);
  }
  ngOnInit(): void {
    this.form.controls.startsAt.setValue(this.local());
    this.selected.set(this.initialPatient() ?? null);
    this.search.valueChanges
      .pipe(
        startWith(''),
        switchMap((query) => {
          this.searchError.set('');
          this.searching.set(true);
          return timer(250).pipe(
            switchMap(() =>
              this.session.ownAgendaOnly()
                ? this.api.bookingPatients(query)
                : this.api.patients(query),
            ),
            catchError((e) => {
              this.searchError.set(errorMessage(e));
              return of([]);
            }),
          );
        }),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe((patients) => {
        this.patients.set(patients.filter((p) => p.active));
        this.searching.set(false);
      });
    const practitioner = this.form.controls.practitionerId;
    let autoPicked = false;
    practitioner.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => {
      autoPicked = false;
    });
    this.form.controls.serviceId.valueChanges
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((id) => {
        const service = this.services().find((s) => s.id === id);
        if (!service) return;
        this.form.patchValue({
          durationMinutes: service.durationMinutes,
          expectedPrice: service.price,
        });
        if (service.occupiesPractitioner !== false) {
          if (autoPicked) practitioner.setValue('');
        } else if (!practitioner.value) {
          const own = this.practitioners().find(
            (p) => p.id === this.session.user()?.practitionerId,
          );
          if (own) {
            practitioner.setValue(own.id);
            autoPicked = true;
          }
        }
      });
    this.loadCatalogs();
  }
  protected retryCatalogs(): void {
    if (this.loading() || this.busy() || this.destroyRef.destroyed) return;
    this.loadCatalogs();
  }
  private loadCatalogs(): void {
    this.loading.set(true);
    this.catalogError.set('');
    forkJoin({ services: this.api.services(), practitioners: this.api.practitioners() })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (data) => {
          this.services.set(data.services.filter((s) => s.active));
          this.practitioners.set(data.practitioners.filter((p) => p.active));
          if (this.practitioners().some((p) => p.id === this.initialPractitioner()))
            this.form.controls.practitionerId.setValue(this.initialPractitioner());
          // Prefill duration and price through the same valueChanges path as a manual choice.
          if (this.services().some((service) => service.id === this.initialService()))
            this.form.controls.serviceId.setValue(this.initialService());
          this.loading.set(false);
        },
        error: (e) => {
          this.catalogError.set(errorMessage(e));
          this.loading.set(false);
        },
      });
  }
  async submit(): Promise<void> {
    if (
      this.busy() ||
      this.loading() ||
      this.catalogError() ||
      !this.services().length ||
      !this.practitioners().length
    )
      return;
    this.error.set('');
    this.form.markAllAsTouched();
    if (this.form.invalid || !this.selected()) {
      this.patientRequired.set(!this.selected());
      if (
        this.form.controls.durationMinutes.invalid ||
        this.form.controls.expectedPrice.invalid ||
        this.form.controls.administrativeNotes.invalid
      ) {
        this.moreOptionsOpen.set(true);
      }
      focusFirstInvalidField(this.validationForm()?.nativeElement, this.injector);
      return;
    }
    try {
      const values = this.form.getRawValue();
      const startsAt = resolveAppointmentStart(
        this.form.controls.startsAt,
        this.session.timeZone(),
      );
      if (!startsAt) {
        focusFirstInvalidField(this.validationForm()?.nativeElement, this.injector);
        return;
      }
      const body: Booking = {
        ...values,
        patientId: this.selected()!.id,
        startsAt,
        administrativeNotes: values.administrativeNotes.trim() || null,
      };
      const serialized = JSON.stringify(body);
      if (serialized !== this.lastBody) {
        this.key = crypto.randomUUID();
        this.lastBody = serialized;
      }
      this.busy.set(true);
      await firstValueFrom(this.api.book(body, this.key));
      this.saved.emit();
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
