import { HttpErrorResponse } from '@angular/common/http';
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
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute } from '@angular/router';
import { distinctUntilChanged, map, Subscription } from 'rxjs';
import {
  dateTimeLabel,
  instantDateLabel,
  localDate,
  timeLabel,
  timeZoneLabel,
} from '../../core/clinic-time';
import { Icon } from '../../shared/icon';
import { UiAlert, UiButton, UiCard, UiSkeleton } from '../../shared/ui/primitives';
import { PublicWaitlistOfferApi, type PublicWaitlistOfferView } from './public-waitlist-offer.api';

type Action = 'claim' | 'decline';
type Operation = 'load' | Action;

function errorMessage(status: number, operation: Operation): string {
  switch (status) {
    case 404:
      return 'Ligação inválida ou não encontrada.';
    case 410:
      return 'Esta oferta de vaga já expirou.';
    case 409:
      return operation === 'claim'
        ? 'Esta vaga acabou de ser preenchida por outro cliente.'
        : 'A oferta foi alterada. Verifique o estado atual antes de continuar.';
    case 429:
      return 'Demasiadas tentativas. Aguarde alguns minutos antes de tentar novamente.';
    case 0:
      return 'Não foi possível estabelecer ligação. Verifique a sua ligação à Internet e tente novamente.';
    default:
      return 'Não foi possível concluir o pedido. Tente novamente dentro de momentos.';
  }
}

@Component({
  selector: 'gf-public-waitlist-offer',
  imports: [Icon, UiAlert, UiButton, UiCard, UiSkeleton],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'flex min-h-dvh flex-col bg-canvas text-ink' },
  templateUrl: './public-waitlist-offer.html',
})
export class PublicWaitlistOffer {
  private readonly api = inject(PublicWaitlistOfferApi);
  private readonly destroy = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly heading = viewChild<ElementRef<HTMLHeadingElement>>('heading');
  private readonly keys = new Map<string, string>();
  private token = '';
  private current?: Subscription;

  protected readonly offer = signal<PublicWaitlistOfferView | null>(null);
  protected readonly busy = signal<Operation | null>(null);
  protected readonly error = signal('');
  protected readonly retryLoad = signal(false);
  protected readonly removeFromWaitlist = signal(false);
  protected readonly schedule = computed(() => {
    const item = this.offer();
    if (!item) return null;
    const { startsAt, endsAt, expiresAt, timeZone } = item;
    return {
      date: instantDateLabel(startsAt, timeZone),
      start: timeLabel(startsAt, timeZone),
      end: timeLabel(endsAt, timeZone),
      endDate:
        localDate(startsAt, timeZone) === localDate(endsAt, timeZone)
          ? null
          : instantDateLabel(endsAt, timeZone),
      zone: timeZoneLabel(timeZone),
      expiry: dateTimeLabel(expiresAt, timeZone),
    };
  });

  constructor() {
    // Re-read the server's decision if the offer expires while this page is open.
    effect((onCleanup) => {
      const item = this.offer();
      if (item?.status !== 'Pending' || !item.slotAvailable) return;
      const delay = Date.parse(item.expiresAt) - Date.now();
      if (!(delay > 0 && delay <= 2_147_483_647)) return;
      const timer = setTimeout(() => {
        if (!this.busy() && this.offer() === item) this.load();
      }, delay);
      onCleanup(() => clearTimeout(timer));
    });
    inject(ActivatedRoute)
      .paramMap.pipe(
        map((params) => params.get('token') ?? ''),
        distinctUntilChanged(),
        takeUntilDestroyed(),
      )
      .subscribe((token) => {
        this.token = token;
        this.keys.clear();
        this.load();
      });
  }

  protected load(conflict: Action | null = null): void {
    this.current?.unsubscribe();
    this.offer.set(null);
    this.removeFromWaitlist.set(false);
    this.retryLoad.set(false);
    this.error.set(conflict ? errorMessage(409, conflict) : '');
    if (!this.token || this.token === '.' || this.token === '..') {
      this.busy.set(null);
      this.error.set(errorMessage(404, 'load'));
      return;
    }
    this.busy.set('load');
    this.current = this.api
      .getSummary(this.token)
      .pipe(takeUntilDestroyed(this.destroy))
      .subscribe({
        next: (offer) => {
          this.busy.set(null);
          this.offer.set(offer);
          if (conflict) {
            if (offer.status === 'Claimed' || offer.status === 'Declined') this.error.set('');
            this.focusHeading();
          }
        },
        error: (error: unknown) => this.failed(error, 'load'),
      });
  }

  protected submit(action: Action): void {
    const item = this.offer();
    if (this.busy() || item?.status !== 'Pending' || !item.slotAvailable) return;
    if (action === 'claim' ? !item.canClaim : !item.canDecline) return;

    // A lost response can follow a committed write. Each distinct payload keeps its own key.
    const remove = action === 'decline' && this.removeFromWaitlist();
    const payload = remove ? 'decline-and-remove' : action;
    const key = this.keys.get(payload) ?? crypto.randomUUID();
    this.keys.set(payload, key);
    const request =
      action === 'claim'
        ? this.api.claim(this.token, key)
        : this.api.decline(this.token, remove, key);
    this.error.set('');
    this.busy.set(action);
    this.current = request.pipe(takeUntilDestroyed(this.destroy)).subscribe({
      next: ({ offer }) => {
        this.busy.set(null);
        this.offer.set(offer);
        this.removeFromWaitlist.set(false);
        this.focusHeading();
      },
      error: (error: unknown) => this.failed(error, action),
    });
  }

  private failed(error: unknown, operation: Operation): void {
    const status = error instanceof HttpErrorResponse ? error.status : 0;
    if (status === 409 && operation !== 'load') {
      this.load(operation);
      return;
    }
    this.busy.set(null);
    this.error.set(errorMessage(status, operation));
    if (status === 404 || status === 410) {
      this.offer.set(null);
      this.removeFromWaitlist.set(false);
    } else {
      this.retryLoad.set(operation === 'load');
    }
    this.focusHeading();
  }

  private focusHeading(): void {
    const token = this.token;
    afterNextRender(
      () => {
        if (token === this.token) this.heading()?.nativeElement.focus();
      },
      { injector: this.injector },
    );
  }
}
