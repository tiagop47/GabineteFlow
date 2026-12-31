import { HttpErrorResponse } from '@angular/common/http';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  ElementRef,
  inject,
  Injector,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute } from '@angular/router';
import { distinctUntilChanged, map, Observable, Subscription } from 'rxjs';
import {
  dateLabel,
  dateTimeLabel,
  localDate,
  timeLabel,
  timeZoneLabel,
} from '../../core/clinic-time';
import { Icon } from '../../shared/icon';
import { StatusBadge } from '../../shared/status-badge';
import { UiAlert, UiButton, UiCard, UiField, UiSkeleton } from '../../shared/ui/primitives';
import {
  PublicAppointmentConfirmationApi,
  type PublicAppointmentConfirmationView,
} from './public-appointment-confirmation.api';

type Action = 'confirm' | 'reschedule';

function errorMessage(status: number): string {
  switch (status) {
    case 404:
      return 'Este link é inválido. Verifique a mensagem que recebeu ou contacte o gabinete.';
    case 410:
      return 'Este link expirou ou foi substituído. Use o link mais recente ou contacte o gabinete.';
    case 409:
      return 'A marcação foi alterada. Verifique o estado atual antes de continuar.';
    case 429:
      return 'Demasiadas tentativas. Aguarde alguns minutos antes de tentar novamente.';
    case 0:
      return 'Não foi possível estabelecer ligação. Verifique a sua ligação à Internet e tente novamente.';
    default:
      return 'Não foi possível concluir o pedido. Tente novamente dentro de momentos.';
  }
}

@Component({
  selector: 'gf-public-appointment-confirmation',
  imports: [Icon, StatusBadge, UiAlert, UiButton, UiCard, UiField, UiSkeleton],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'flex min-h-dvh flex-col bg-canvas text-ink' },
  templateUrl: './public-appointment-confirmation.html',
})
export class PublicAppointmentConfirmation {
  private readonly api = inject(PublicAppointmentConfirmationApi);
  private readonly destroy = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly noteField = viewChild<ElementRef<HTMLTextAreaElement>>('noteField');
  private readonly requestButton = viewChild<ElementRef<HTMLButtonElement>>('requestButton');
  private readonly heading = viewChild<ElementRef<HTMLHeadingElement>>('heading');

  private token = '';
  private sequence = 0;
  private current?: Subscription;
  private attempt?: { action: Action; note: string | null; key: string };

  protected readonly appointment = signal<PublicAppointmentConfirmationView | null>(null);
  protected readonly busy = signal<'load' | Action | null>(null);
  protected readonly error = signal<number | null>(null);
  protected readonly errorMessage = errorMessage;
  protected readonly applied = signal<Action | null>(null);
  protected readonly editing = signal(false);
  protected readonly note = signal('');
  protected readonly noteLimit = 300;
  protected readonly tooLong = computed(() => this.note().length > this.noteLimit);
  protected readonly dateTimeLabel = dateTimeLabel;
  protected readonly timeZoneLabel = timeZoneLabel;
  protected readonly schedule = computed(() => {
    const item = this.appointment();
    if (!item) return null;
    const { startsAt, endsAt, timeZone } = item;
    const start = localDate(startsAt, timeZone);
    const end = localDate(endsAt, timeZone);
    return {
      date: dateLabel(start),
      start: timeLabel(startsAt, timeZone),
      end: timeLabel(endsAt, timeZone),
      endDate: end === start ? null : dateLabel(end),
    };
  });

  constructor() {
    inject(ActivatedRoute)
      .paramMap.pipe(
        map((params) => params.get('token') ?? ''),
        distinctUntilChanged(),
        takeUntilDestroyed(),
      )
      .subscribe((token) => {
        this.token = token;
        this.load();
      });
  }

  protected load(afterConflict = false): void {
    this.current?.unsubscribe();
    this.attempt = undefined;
    this.appointment.set(null);
    this.applied.set(null);
    this.editing.set(false);
    this.note.set('');
    this.error.set(afterConflict ? 409 : null);
    if (!this.token || this.token === '.' || this.token === '..') {
      this.busy.set(null);
      this.error.set(404);
      return;
    }
    this.send(
      'load',
      this.api.getSummary(this.token),
      (item) => this.appointment.set(item),
      afterConflict,
    );
  }

  protected edit(open: boolean): void {
    if (this.busy()) return;
    this.error.set(null);
    this.editing.set(open);
    this.note.set('');
    this.focusAfterRender(open ? this.noteField : this.requestButton);
  }

  protected submit(action: Action): void {
    const item = this.appointment();
    if (!item || this.busy()) return;
    if (action === 'confirm' && (!item.canConfirm || this.editing())) return;
    if (
      action === 'reschedule' &&
      (!item.canRequestReschedule || !this.editing() || this.tooLong())
    )
      return;

    const note = action === 'reschedule' ? this.note().trim() || null : null;
    const key = this.idempotencyKey(action, note);
    const request =
      action === 'confirm'
        ? this.api.confirm(this.token, key)
        : this.api.requestReschedule(this.token, note, key);
    this.error.set(null);
    this.send(action, request, ({ appointment, alreadyApplied }) => {
      this.appointment.set(appointment);
      this.applied.set(alreadyApplied ? null : action);
      this.attempt = undefined;
      this.editing.set(false);
      this.note.set('');
      this.focusAfterRender(this.heading);
    });
  }

  // A lost response may follow a committed write. Only reuse the key for the same payload.
  private idempotencyKey(action: Action, note: string | null): string {
    if (this.attempt?.action !== action || this.attempt.note !== note) {
      this.attempt = { action, note, key: crypto.randomUUID() };
    }
    return this.attempt.key;
  }

  private send<T>(
    operation: 'load' | Action,
    request: Observable<T>,
    apply: (value: T) => void,
    afterConflict = false,
  ): void {
    const sequence = ++this.sequence;
    this.busy.set(operation);
    this.current = request.pipe(takeUntilDestroyed(this.destroy)).subscribe({
      next: (value) => {
        if (sequence !== this.sequence) return;
        this.busy.set(null);
        apply(value);
      },
      error: (error: unknown) => {
        if (sequence !== this.sequence) return;
        const status = error instanceof HttpErrorResponse ? error.status : 0;
        this.busy.set(null);
        if (status === 409 && !afterConflict) {
          this.load(true);
          return;
        }
        this.error.set(status);
        if (status === 404 || status === 410) {
          this.appointment.set(null);
          this.note.set('');
          this.attempt = undefined;
        }
      },
    });
  }

  private focusAfterRender(target: () => ElementRef<HTMLElement> | undefined): void {
    const sequence = this.sequence;
    afterNextRender(
      () => {
        if (sequence === this.sequence) target()?.nativeElement.focus();
      },
      { injector: this.injector },
    );
  }
}
