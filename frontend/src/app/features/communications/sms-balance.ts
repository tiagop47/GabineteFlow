import { HttpClient } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  input,
  OnInit,
  signal,
} from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { firstValueFrom, map, Observable, of, switchMap, timer } from 'rxjs';
import { Session } from '../../core/auth';
import { localDate, timeLabel } from '../../core/clinic-time';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';

export interface SmsBalanceView {
  smsCreditsAvailable: number | null;
  smsBalanceReadAt: string | null;
  smsBalanceCheckedAt: string | null;
  smsBalanceStatus: 'ok' | 'falhou' | 'desconhecido';
  smsBalanceMessage: string | null;
  refreshDeferred?: boolean;
  refreshInProgress?: boolean;
  nextRefreshAt?: string | null;
}

const minimumRefreshMs = 2 * 60_000;
const balanceEndpoint = '/api/communications/sms-balance';
const maximumStatusChecks = 20;

@Component({
  selector: 'gf-sms-balance',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [...UI_PRIMITIVES],
  template: `
    @let current = balance();
    <div role="status">
      @if (current.smsCreditsAvailable !== null) {
        <span>{{ current.smsCreditsAvailable }}</span>
      }
      <span class="block text-xs font-normal text-muted">{{ readingLabel() }}</span>
    </div>
    @if (ready()) {
      <button
        gfButton
        variant="quiet"
        class="mt-1 text-sm"
        [disabled]="loading()"
        (click)="refresh()"
      >
        {{ loading() ? 'A atualizar…' : 'Atualizar saldo' }}
      </button>
    } @else {
      <p class="m-0 mt-1 text-xs font-normal text-muted">
        Disponível quando o canal SMS estiver ativo.
      </p>
    }
    @if (refreshLabel(); as label) {
      <p role="status" class="m-0 mt-1 text-xs font-normal text-muted">{{ label }}</p>
    }
    @if (error(); as message) {
      <gf-alert class="text-sm font-normal" tone="danger">{{ message }}</gf-alert>
    }
  `,
})
export class SmsBalance implements OnInit {
  readonly initialBalance = input.required<SmsBalanceView>();
  readonly ready = input.required<boolean>();
  private readonly http = inject(HttpClient);
  private readonly session = inject(Session);
  private readonly destroyRef = inject(DestroyRef);
  private readonly updated = signal<SmsBalanceView | null>(null);
  private readonly requestError = signal<string | null>(null);
  private readonly now = toSignal(timer(0, 60_000).pipe(map(() => Date.now())), {
    initialValue: Date.now(),
  });
  protected readonly loading = signal(false);
  protected readonly balance = computed(() => this.updated() ?? this.initialBalance());
  protected readonly error = computed(
    () =>
      this.requestError() ??
      (this.balance().smsBalanceStatus === 'falhou' ? this.balance().smsBalanceMessage : null),
  );
  protected readonly refreshLabel = computed(() => {
    const { refreshDeferred, refreshInProgress, nextRefreshAt, smsBalanceStatus } = this.balance();
    if (refreshInProgress && this.loading()) return 'Leitura de saldo em curso.';
    if (!refreshDeferred || !nextRefreshAt || refreshInProgress) return null;
    const message = smsBalanceStatus === 'ok' ? 'Atualizado há pouco' : 'Tentativa recente';
    return `${message}; pode atualizar às ${timeLabel(nextRefreshAt, this.session.timeZone())}.`;
  });
  protected readonly readingLabel = computed(() => {
    const { smsBalanceReadAt: readAt, smsBalanceStatus: status } = this.balance();
    if (!readAt) return 'Saldo desconhecido';
    const zone = this.session.timeZone();
    const time = timeLabel(readAt, zone);
    const sameDay = localDate(readAt, zone) === localDate(new Date(this.now()).toISOString(), zone);
    const day = sameDay
      ? 'hoje'
      : new Intl.DateTimeFormat('pt-PT', {
          timeZone: zone,
          day: '2-digit',
          month: '2-digit',
          year: 'numeric',
        }).format(new Date(readAt));
    if (status !== 'ok' || this.requestError())
      return `Último saldo conhecido de ${day} às ${time}`;
    if (!sameDay) return `Lido em ${day} às ${time}`;
    const minutes = Math.max(0, Math.floor((this.now() - Date.parse(readAt)) / 60_000));
    return minutes < 60 ? `Lido há ${minutes} min` : `Lido às ${time}`;
  });

  ngOnInit(): void {
    const initial = this.initialBalance();
    if (initial.refreshInProgress && this.ready()) {
      void this.updateBalance(of(initial));
    } else if (
      !initial.smsBalanceCheckedAt ||
      Date.now() - Date.parse(initial.smsBalanceCheckedAt) >= minimumRefreshMs
    ) {
      void this.refresh();
    }
  }

  protected refresh(): void {
    if (!this.ready() || this.loading()) return;
    void this.updateBalance(this.http.post<SmsBalanceView>(`${balanceEndpoint}/refresh`, null));
  }

  private async updateBalance(request: Observable<SmsBalanceView>): Promise<void> {
    this.loading.set(true);
    this.requestError.set(null);
    try {
      this.updated.set(await firstValueFrom(request.pipe(takeUntilDestroyed(this.destroyRef))));
      if (this.balance().refreshInProgress) await this.followReading();
    } catch {
      if (!this.destroyRef.destroyed)
        this.requestError.set('Não foi possível atualizar o saldo de SMS. Tente novamente.');
    } finally {
      this.loading.set(false);
    }
  }

  private async followReading(): Promise<void> {
    for (let check = 0; check < maximumStatusChecks && this.balance().refreshInProgress; check++) {
      const current = await firstValueFrom(
        timer(1_000).pipe(
          switchMap(() => this.http.get<SmsBalanceView>(balanceEndpoint)),
          takeUntilDestroyed(this.destroyRef),
        ),
      );
      this.updated.set(current);
    }
    if (this.balance().refreshInProgress)
      this.requestError.set('A leitura de saldo ainda está em curso. Tente novamente.');
  }
}
