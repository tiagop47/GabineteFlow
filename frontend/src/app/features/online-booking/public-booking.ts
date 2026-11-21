import { HttpBackend, HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  ElementRef,
  inject,
  Injector,
  input,
  OnInit,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import {
  AbstractControl,
  FormBuilder,
  ReactiveFormsModule,
  ValidationErrors,
  Validators,
} from '@angular/forms';
import { RouterLink } from '@angular/router';
import { firstValueFrom, Subject, takeUntil } from 'rxjs';
import { addDays, dateLabel, timeLabel, today } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { PublicCrashState } from '../../core/public-error-handler';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { PublicAvailability } from './public-availability';
import { capitalizeLabel, PublicAvatar, PublicHeader, publicTimeZoneNote } from './public-chrome';
import { PublicState } from './public-state';
import { BookingPrivacy } from './booking-privacy';
import {
  COUNTRY_DIAL_CODES,
  DEFAULT_COUNTRY_CODE,
  formatInternationalPhone,
  splitPhone,
} from '../../core/phone';
import {
  OnlineBookingApi,
  OnlineBookingReceipt,
  PublicBookingPage,
  PublicSlot,
} from './online-booking-api';

type BookingPageState = 'loading' | 'ready' | 'not-found' | 'server-error' | 'booking-unavailable';
type ReferenceCopyState = 'idle' | 'copied' | 'failed';

/** 9 digits, or + and 9–15 digits, ignoring spaces, brackets, dots and hyphens. */
function phoneNumber(control: AbstractControl<string>): ValidationErrors | null {
  const value = (control.value ?? '').replace(/[\s().-]/g, '');
  return !value || /^(\+\d{9,15}|\d{9})$/.test(value) ? null : { phone: true };
}

@Component({
  selector: 'gf-public-booking',
  imports: [
    ReactiveFormsModule,
    RouterLink,
    PublicAvailability,
    PublicAvatar,
    PublicHeader,
    PublicState,
    BookingPrivacy,
    ...UI_PRIMITIVES,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-h-dvh bg-canvas text-ink' },
  templateUrl: './public-booking.html',
})
export class PublicBooking implements OnInit {
  readonly slug = input.required<string>();
  readonly conta = input<string>();
  readonly servico = input<string>();
  readonly profissional = input<string>();
  private readonly api = inject(OnlineBookingApi);
  private readonly portalHttp = new HttpClient(inject(HttpBackend));
  private readonly destroy = inject(DestroyRef);
  protected readonly crash = inject(PublicCrashState);
  private readonly cancelSlots = new Subject<void>();
  private revision = 0;
  private copyRevision = 0;
  private requestKey = crypto.randomUUID();
  private requestBody = '';
  protected readonly heading = viewChild<ElementRef<HTMLElement>>('stepHeading');
  private readonly receiptHeading = viewChild<ElementRef<HTMLHeadingElement>>('receiptHeading');
  private readonly injector = inject(Injector);
  protected readonly labels = ['Serviço', 'Horário', 'Os seus dados', 'Rever pedido'];
  protected readonly step = signal(0);
  protected readonly countryCodes = COUNTRY_DIAL_CODES;
  protected readonly form = inject(FormBuilder).nonNullable.group({
    name: ['', [Validators.required, Validators.minLength(3), Validators.maxLength(100)]],
    countryCode: [DEFAULT_COUNTRY_CODE],
    // Checked as the client types it ("912 789 456"): the same normalization review() applies before sending.
    phone: ['', [Validators.required, phoneNumber]],
    email: ['', [Validators.email, Validators.maxLength(254)]],
    consent: [false, Validators.requiredTrue],
    website: [''],
  });
  private readonly countryCode = toSignal(this.form.controls.countryCode.valueChanges, {
    initialValue: this.form.controls.countryCode.value,
  });
  private readonly phone = toSignal(this.form.controls.phone.valueChanges, {
    initialValue: this.form.controls.phone.value,
  });
  protected readonly selectedPhonePlaceholder = computed(() => {
    const code = this.countryCode();
    return COUNTRY_DIAL_CODES.find((c) => c.code === code)?.placeholder || '912 345 678';
  });
  protected readonly formattedPhone = computed(() => {
    const raw = this.phone();
    const code = this.countryCode();
    return formatInternationalPhone(code, raw) || raw;
  });
  protected readonly pageState = signal<BookingPageState>('loading');
  protected readonly page = signal<PublicBookingPage | null>(null);
  protected readonly serviceId = signal<string | null>(null);
  protected readonly service = computed(() =>
    this.page()?.services.find((s) => s.id === this.serviceId()),
  );
  protected readonly timeZoneNote = computed(() => publicTimeZoneNote(this.page()?.timeZone));
  protected readonly serviceSearch = signal('');
  protected readonly services = computed(() => {
    const normalize = (text: string) =>
      text
        .normalize('NFD')
        .replace(/[\u0300-\u036f]/g, '')
        .toLowerCase();
    const term = normalize(this.serviceSearch().trim());
    return this.page()?.services.filter((s) => normalize(s.name).includes(term)) ?? [];
  });
  protected readonly practitionerId = signal<string | null>(null);
  protected readonly selectedPractitioner = computed(
    () => this.page()?.practitioners.find((p) => p.id === this.practitionerId()) ?? null,
  );
  protected readonly date = signal('');
  protected readonly slots = signal<PublicSlot[]>([]);
  protected readonly loadingSlots = signal(false);
  protected readonly slotsReadAt = signal<string | null>(null);
  protected readonly visiblePractitioners = computed(
    () =>
      this.page()?.practitioners.filter(
        (person) => !this.practitionerId() || person.id === this.practitionerId(),
      ) ?? [],
  );
  protected readonly serviceEquipment = computed(() => {
    const id = this.service()?.equipmentId;
    if (!id) return [];
    return (this.page()?.equipment ?? []).filter((item) => item.id === id);
  });
  protected readonly chosen = signal<PublicSlot | null>(null);
  protected readonly sending = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly slotError = signal<string | null>(null);
  protected readonly searchNotice = signal<string | null>(null);
  protected readonly receipt = signal<OnlineBookingReceipt | null>(null);
  protected readonly referenceCopyState = signal<ReferenceCopyState>('idle');
  protected readonly portalBooking = computed(() => this.conta() === '1');
  protected readonly firstDay = computed(() => (this.page() ? today(this.page()!.timeZone) : ''));
  protected readonly lastDay = computed(() =>
    this.page() ? addDays(this.firstDay(), this.page()!.maxDaysAhead) : '',
  );
  protected readonly days = computed(() =>
    this.date()
      ? Array.from({ length: 7 }, (_, i) => addDays(this.date(), i)).filter(
          (d) => d <= this.lastDay(),
        )
      : [],
  );
  protected readonly periods = computed(() =>
    [
      { name: 'Madrugada', from: 0, to: 6 },
      { name: 'Manhã', from: 6, to: 12 },
      { name: 'Tarde', from: 12, to: 18 },
      { name: 'Noite', from: 18, to: 24 },
    ]
      .map((period) => ({
        ...period,
        slots: this.slots().filter((slot) => {
          const hour = Number(this.time(slot.startsAt).split(':')[0]);
          return hour >= period.from && hour < period.to;
        }),
      }))
      .filter((period) => period.slots.length),
  );

  async ngOnInit(): Promise<void> {
    this.crash.reset();
    await this.loadPage();
  }

  protected async loadPage(): Promise<void> {
    this.crash.reset();
    this.pageState.set('loading');
    this.page.set(null);
    this.serviceId.set(null);
    this.practitionerId.set(null);
    this.chosen.set(null);
    this.receipt.set(null);
    this.copyRevision++;
    this.referenceCopyState.set('idle');
    this.step.set(0);
    try {
      const page = await firstValueFrom(
        this.api.page(this.slug()).pipe(takeUntilDestroyed(this.destroy)),
      );
      this.page.set(page);
      this.date.set(this.firstDay());
      const preselectedPractitioner = this.profissional()?.trim();
      if (
        preselectedPractitioner &&
        page.practitioners.some((p) => p.id === preselectedPractitioner)
      ) {
        this.practitionerId.set(preselectedPractitioner);
      }
      if (!page.practitioners.length) {
        this.pageState.set('booking-unavailable');
        return;
      }
      this.pageState.set('ready');
      const preselectedService = this.servico()?.trim();
      if (preselectedService && page.services.some((s) => s.id === preselectedService)) {
        this.chooseService(preselectedService);
      }
    } catch (err) {
      if (this.destroy.destroyed) return;
      if (err instanceof HttpErrorResponse && err.status === 404) {
        this.pageState.set('not-found');
      } else {
        this.pageState.set('server-error');
      }
    }
  }

  protected reloadPage(): void {
    void this.loadPage();
  }
  protected go(step: number): void {
    if (this.sending() || step > this.step()) return;
    this.move(step);
  }
  private move(step: number): void {
    this.step.set(step);
    const el = this.heading()?.nativeElement;
    if (el) el.focus();
    else queueMicrotask(() => this.heading()?.nativeElement.focus());
  }
  protected chooseService(id: string): void {
    if (this.sending()) return;
    this.serviceId.set(id);
    this.error.set(null);
    this.move(1);
    void this.loadSlots();
  }
  protected clearPractitioner(): void {
    this.choosePractitioner('');
    this.heading()?.nativeElement.focus();
  }
  protected choosePractitioner(id: string): void {
    this.practitionerId.set(id || null);
    void this.loadSlots();
  }
  protected chooseDate(value: string): void {
    if (!value || value < this.firstDay() || value > this.lastDay()) return;
    this.date.set(value);
    void this.loadSlots();
  }
  protected shift(days: number): string {
    return addDays(this.date(), days);
  }
  protected time(instant: string): string {
    return timeLabel(instant, this.page()!.timeZone);
  }
  protected longDate(instant: string): string {
    return capitalizeLabel(
      new Intl.DateTimeFormat('pt-PT', {
        timeZone: this.page()!.timeZone,
        weekday: 'long',
        day: 'numeric',
        month: 'long',
      }).format(new Date(instant)),
    );
  }
  protected longDay(day: string): string {
    return dateLabel(day);
  }
  protected longDayHeading(day: string): string {
    return capitalizeLabel(dateLabel(day));
  }
  protected shortDay(day: string): string {
    return dateLabel(day, true);
  }
  protected selectSlot(slot: PublicSlot): void {
    this.chosen.set(slot);
    this.error.set(null);
    this.move(2);
  }
  protected review(): void {
    const raw = this.form.controls.phone.value.replace(/[\s().-]/g, '');
    if (raw.startsWith('+') || raw.startsWith('00')) {
      const { code, number } = splitPhone(raw);
      this.form.controls.countryCode.setValue(code);
      this.form.controls.phone.setValue(number);
    } else {
      this.form.controls.phone.setValue(raw);
    }
    this.form.controls.name.setValue(this.form.controls.name.value.trim());
    this.form.controls.email.setValue(this.form.controls.email.value.trim());
    this.form.markAllAsTouched();
    if (this.form.valid && this.chosen()) this.move(3);
  }
  /** One explicit search checks at most seven days sequentially, stopping on errors/rate limits. */
  protected async findNext(): Promise<void> {
    if (!this.loadingSlots()) await this.loadSlots(true);
  }
  protected retrySlots(): void {
    void this.loadSlots();
  }
  private async loadSlots(findNext = false): Promise<void> {
    const service = this.serviceId();
    if (!service || !this.date()) return;
    const revision = ++this.revision;
    this.cancelSlots.next();
    this.chosen.set(null);
    this.slots.set([]);
    this.slotsReadAt.set(null);
    this.slotError.set(null);
    this.searchNotice.set(null);
    this.loadingSlots.set(true);
    const start = findNext ? addDays(this.date(), 1) : this.date();
    let lastChecked = '';
    try {
      for (let i = 0; i < (findNext ? 7 : 1); i++) {
        const day = addDays(start, i);
        if (day > this.lastDay()) break;
        const found = await firstValueFrom(
          this.api
            .slots(this.slug(), service, day, this.practitionerId())
            .pipe(takeUntil(this.cancelSlots), takeUntilDestroyed(this.destroy)),
        );
        if (revision !== this.revision || this.destroy.destroyed) return;
        lastChecked = day;
        if (found.length || !findNext) {
          this.date.set(day);
          this.slots.set(found);
          this.slotsReadAt.set(new Date().toISOString());
          if (findNext) this.searchNotice.set(`Encontrámos horários em ${this.longDay(day)}.`);
          return;
        }
      }
      if (lastChecked) {
        this.date.set(lastChecked);
        this.slotsReadAt.set(new Date().toISOString());
        this.searchNotice.set(
          `Sem vagas nos dias pesquisados, até ${this.longDay(lastChecked)}. Pode continuar a procurar.`,
        );
      }
    } catch (error) {
      if (revision === this.revision && !this.destroy.destroyed)
        this.slotError.set(errorMessage(error));
    } finally {
      if (revision === this.revision && !this.destroy.destroyed) this.loadingSlots.set(false);
    }
  }
  protected async submit(): Promise<void> {
    const slot = this.chosen();
    if (this.form.invalid || this.sending() || !slot || this.step() !== 3 || this.receipt()) return;
    const value = this.form.getRawValue();
    const rawNumber = value.phone.replace(/[\s().-]/g, '');
    const normalizedPhone = formatInternationalPhone(value.countryCode, rawNumber) || rawNumber;
    const body = {
      serviceId: this.serviceId()!,
      practitionerId: slot.practitionerId,
      startsAt: slot.startsAt,
      name: value.name.trim(),
      phone: normalizedPhone,
      email: value.email.trim() || null,
      consent: value.consent,
      website: value.website,
    };
    // Preserve the key after an uncertain network response. Only a changed payload starts another attempt.
    const signature = JSON.stringify(body);
    if (this.requestBody && signature !== this.requestBody) this.requestKey = crypto.randomUUID();
    this.requestBody = signature;
    this.sending.set(true);
    this.error.set(null);
    try {
      const request = this.portalBooking()
        ? await this.requestFromPortal(body)
        : this.api.request(this.slug(), body, this.requestKey);
      this.copyRevision++;
      this.referenceCopyState.set('idle');
      this.receipt.set(await firstValueFrom(request.pipe(takeUntilDestroyed(this.destroy))));
      afterNextRender(() => this.receiptHeading()?.nativeElement.focus(), {
        injector: this.injector,
      });
    } catch (error) {
      if (this.destroy.destroyed) return;
      const sessionExpired =
        this.portalBooking() && error instanceof HttpErrorResponse && error.status === 401;
      this.error.set(
        sessionExpired
          ? 'A sessão terminou. Volte à Área de cliente para entrar.'
          : errorMessage(error),
      );
      if (error instanceof HttpErrorResponse && error.status === 409) {
        this.move(1);
        await this.loadSlots();
      }
    } finally {
      this.sending.set(false);
    }
  }

  private async requestFromPortal(body: Parameters<OnlineBookingApi['request']>[1]) {
    const endpoint = `/api/patient-portal/session/${encodeURIComponent(this.slug())}`;
    const { token } = await firstValueFrom(
      this.portalHttp.get<{ token: string }>(endpoint).pipe(takeUntilDestroyed(this.destroy)),
    );
    return this.portalHttp.post<OnlineBookingReceipt>(endpoint + '/requests', body, {
      headers: { 'X-CSRF-TOKEN': token, 'Idempotency-Key': this.requestKey },
    });
  }

  protected async copyReference(): Promise<void> {
    const reference = this.receipt()?.reference.trim();
    if (!reference) return;
    const revision = ++this.copyRevision;
    const clipboard = typeof navigator !== 'undefined' ? navigator.clipboard : undefined;
    if (typeof clipboard?.writeText !== 'function') {
      this.referenceCopyState.set('failed');
      return;
    }
    try {
      await clipboard.writeText(reference);
      if (revision !== this.copyRevision || this.destroy.destroyed) return;
      this.referenceCopyState.set('copied');
    } catch {
      if (revision !== this.copyRevision || this.destroy.destroyed) return;
      this.referenceCopyState.set('failed');
    }
  }

  protected downloadReceipt(): void {
    const r = this.receipt();
    if (!r) return;
    const text = [
      this.page()!.clinicName,
      'Pedido de marcação — aguarda confirmação',
      `Referência: ${r.reference}`,
      r.serviceName,
      `Profissional: ${r.practitionerName}`,
      `${this.longDate(r.startsAt)}, ${this.time(r.startsAt)}–${this.time(r.endsAt)}`,
      `Fuso horário: ${this.page()!.timeZone}`,
      'O gabinete irá contactá-lo por telefone para confirmar.',
      'Este comprovativo não confirma a consulta nem constitui um recibo de pagamento.',
    ].join('\n');
    const url = URL.createObjectURL(new Blob([text], { type: 'text/plain;charset=utf-8' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = `pedido-${r.reference}.txt`;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }
}
