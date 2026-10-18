import { ChangeDetectionStrategy, Component, computed, inject, input, OnInit, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { addDays, dateLabel, timeLabel, today } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import {
  OnlineBookingApi,
  OnlineBookingReceipt,
  PublicBookingPage,
  PublicSlot,
} from './online-booking-api';

/**
 * Public booking page (/marcar/:slug): service → time → contact. The request holds the slot and the
 * reception confirms it by phone; nothing is sent automatically while deliveries are blocked.
 */
@Component({
  selector: 'gf-public-booking',
  imports: [ReactiveFormsModule, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-h-dvh bg-canvas text-ink' },
  template: `
    <main class="mx-auto flex max-w-2xl flex-col gap-6 px-4 py-8 md:py-12">
      @if (loadError()) {
        <gf-empty-state title="Página de marcação indisponível" [description]="loadError()!" />
      } @else if (page(); as p) {
        <header>
          <p class="m-0 text-sm text-muted">Marcação online</p>
          <h1 class="m-0 text-2xl font-semibold tracking-tight md:text-3xl">{{ p.clinicName }}</h1>
          @if (p.intro) {
            <p class="mt-2 mb-0 text-base text-muted">{{ p.intro }}</p>
          }
        </header>

        @if (receipt(); as r) {
          <section gfCard class="flex flex-col gap-3 p-6" aria-live="polite">
            <h2 class="m-0 text-xl font-semibold">Pedido enviado</h2>
            <p class="m-0">
              {{ r.serviceName }} com {{ r.practitionerName }},
              {{ longDate(r.startsAt) }} às {{ time(r.startsAt) }}.
            </p>
            <gf-alert tone="info">
              O horário fica reservado para si. O gabinete vai confirmar a marcação por telefone.
            </gf-alert>
            <p class="m-0 text-sm text-muted">Referência do pedido: <strong class="text-ink">{{ r.reference }}</strong></p>
          </section>
        } @else {
          <section gfCard class="flex flex-col gap-3 p-4 md:p-6" aria-labelledby="step-service">
            <h2 id="step-service" class="m-0 text-lg font-semibold">1. Serviço</h2>
            <div class="grid gap-2 sm:grid-cols-2" role="radiogroup" aria-labelledby="step-service">
              @for (s of p.services; track s.id) {
                <button
                  gfButton
                  role="radio"
                  [attr.aria-checked]="serviceId() === s.id"
                  [variant]="serviceId() === s.id ? 'primary' : 'secondary'"
                  class="justify-between"
                  (click)="chooseService(s.id)"
                >
                  <span>{{ s.name }}</span><span class="text-xs font-normal">{{ s.durationMinutes }} min</span>
                </button>
              }
            </div>
          </section>

          @if (serviceId()) {
            <section gfCard class="flex flex-col gap-4 p-4 md:p-6" aria-labelledby="step-time">
              <h2 id="step-time" class="m-0 text-lg font-semibold">2. Dia e hora</h2>
              <div class="grid gap-3 sm:grid-cols-2">
                <label class="flex flex-col gap-1 text-sm font-medium">
                  Profissional
                  <select gfField [value]="practitionerId() ?? ''" (change)="choosePractitioner($any($event.target).value)">
                    <option value="">Qualquer profissional</option>
                    @for (person of p.practitioners; track person.id) {
                      <option [value]="person.id">{{ person.name }}</option>
                    }
                  </select>
                </label>
                <label class="flex flex-col gap-1 text-sm font-medium">
                  Dia
                  <input gfField type="date" [min]="firstDay()" [max]="lastDay()" [value]="date()"
                    (change)="chooseDate($any($event.target).value)" />
                </label>
              </div>
              <div class="flex items-center justify-between gap-2">
                <button gfButton variant="quiet" [disabled]="date() <= firstDay()" (click)="chooseDate(shift(-1))">Dia anterior</button>
                <span class="text-sm font-medium">{{ longDay(date()) }}</span>
                <button gfButton variant="quiet" [disabled]="date() >= lastDay()" (click)="chooseDate(shift(1))">Dia seguinte</button>
              </div>
              @if (loadingSlots()) {
                <p class="m-0 text-sm text-muted" role="status">A procurar horários livres…</p>
              } @else if (slots().length === 0) {
                <gf-empty-state title="Sem horários livres neste dia" description="Experimente o dia seguinte ou outro profissional." />
              } @else {
                <div class="grid grid-cols-3 gap-2 sm:grid-cols-4" role="radiogroup" aria-label="Horários livres">
                  @for (slot of slots(); track slot.practitionerId + slot.startsAt) {
                    <button
                      gfButton
                      role="radio"
                      layout="stack"
                      [attr.aria-checked]="chosen() === slot"
                      [variant]="chosen() === slot ? 'primary' : 'secondary'"
                      (click)="chosen.set(slot)"
                    >
                      <span>{{ time(slot.startsAt) }}</span>
                      @if (!practitionerId()) {
                        <span class="text-xs font-normal">{{ slot.practitionerName }}</span>
                      }
                    </button>
                  }
                </div>
              }
            </section>
          }

          @if (chosen(); as slot) {
            <form gfCard class="flex flex-col gap-4 p-4 md:p-6" [formGroup]="form" (ngSubmit)="submit(slot)" aria-labelledby="step-contact">
              <h2 id="step-contact" class="m-0 text-lg font-semibold">3. Os seus dados</h2>
              <p class="m-0 text-sm text-muted">
                {{ longDate(slot.startsAt) }} às {{ time(slot.startsAt) }} com {{ slot.practitionerName }}.
              </p>
              <label class="flex flex-col gap-1 text-sm font-medium">
                Nome completo
                <input gfField formControlName="name" autocomplete="name" required />
              </label>
              <label class="flex flex-col gap-1 text-sm font-medium">
                Telemóvel
                <input gfField formControlName="phone" type="tel" autocomplete="tel" inputmode="tel" required />
              </label>
              <label class="flex flex-col gap-1 text-sm font-medium">
                Email (opcional)
                <input gfField formControlName="email" type="email" autocomplete="email" />
              </label>
              <!-- Honeypot: invisible to people and screen readers; bots fill it. -->
              <input class="sr-only" formControlName="website" tabindex="-1" autocomplete="off" aria-hidden="true" />
              <label class="flex items-start gap-2 text-sm">
                <input type="checkbox" formControlName="consent" class="mt-1 size-4 accent-brand-700" required />
                <span>Autorizo {{ p.clinicName }} a usar estes dados para gerir esta marcação e me contactar sobre ela.</span>
              </label>
              @if (error()) {
                <gf-alert tone="danger">{{ error() }}</gf-alert>
              }
              <button gfButton variant="primary" type="submit" [disabled]="form.invalid || sending()">
                {{ sending() ? 'A enviar…' : 'Pedir marcação' }}
              </button>
            </form>
          }
        }
      } @else {
        <p class="m-0 text-sm text-muted" role="status">A carregar…</p>
      }
    </main>
  `,
})
export class PublicBooking implements OnInit {
  readonly slug = input.required<string>();
  private readonly api = inject(OnlineBookingApi);
  protected readonly form = inject(FormBuilder).nonNullable.group({
    name: ['', [Validators.required, Validators.minLength(3), Validators.maxLength(100)]],
    phone: ['', [Validators.required, Validators.pattern(/^\+?[\d\s().-]{9,20}$/)]],
    email: ['', Validators.email],
    consent: [false, Validators.requiredTrue],
    website: [''],
  });
  protected readonly page = signal<PublicBookingPage | null>(null);
  protected readonly loadError = signal<string | null>(null);
  protected readonly serviceId = signal<string | null>(null);
  protected readonly practitionerId = signal<string | null>(null);
  protected readonly date = signal('');
  protected readonly slots = signal<PublicSlot[]>([]);
  protected readonly loadingSlots = signal(false);
  protected readonly chosen = signal<PublicSlot | null>(null);
  protected readonly sending = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly receipt = signal<OnlineBookingReceipt | null>(null);
  protected readonly firstDay = computed(() => (this.page() ? today(this.page()!.timeZone) : ''));
  protected readonly lastDay = computed(() =>
    this.page() ? addDays(this.firstDay(), this.page()!.maxDaysAhead) : '',
  );
  // One key per attempt: a double click or a network retry never creates two requests.
  private requestKey = crypto.randomUUID();

  async ngOnInit(): Promise<void> {
    try {
      this.page.set(await firstValueFrom(this.api.page(this.slug())));
      this.date.set(this.firstDay());
    } catch {
      this.loadError.set('Este endereço de marcação não existe ou está desativado. Contacte o gabinete por telefone.');
    }
  }

  protected chooseService(id: string): void {
    this.serviceId.set(id);
    void this.loadSlots();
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
    return new Intl.DateTimeFormat('pt-PT', { timeZone: this.page()!.timeZone, weekday: 'long', day: 'numeric', month: 'long' })
      .format(new Date(instant));
  }
  protected longDay(day: string): string {
    return dateLabel(day);
  }

  protected async submit(slot: PublicSlot): Promise<void> {
    if (this.form.invalid || this.sending()) return;
    this.sending.set(true);
    this.error.set(null);
    const value = this.form.getRawValue();
    try {
      this.receipt.set(
        await firstValueFrom(
          this.api.request(
            this.slug(),
            {
              serviceId: this.serviceId()!,
              practitionerId: this.practitionerId() ?? slot.practitionerId,
              startsAt: slot.startsAt,
              name: value.name.trim(),
              phone: value.phone,
              email: value.email.trim() || null,
              consent: value.consent,
              website: value.website,
            },
            this.requestKey,
          ),
        ),
      );
    } catch (error) {
      this.error.set(errorMessage(error));
      this.requestKey = crypto.randomUUID();
      await this.loadSlots(false);
    } finally {
      this.sending.set(false);
    }
  }

  private async loadSlots(resetChoice = true): Promise<void> {
    const service = this.serviceId();
    if (!service || !this.date()) return;
    if (resetChoice) this.chosen.set(null);
    this.loadingSlots.set(true);
    try {
      this.slots.set(await firstValueFrom(this.api.slots(this.slug(), service, this.date(), this.practitionerId())));
    } catch (error) {
      this.slots.set([]);
      this.error.set(errorMessage(error));
    } finally {
      this.loadingSlots.set(false);
    }
  }
}
