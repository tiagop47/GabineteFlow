import {
  ChangeDetectionStrategy,
  Component,
  OnInit,
  computed,
  inject,
  signal,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { euros, today } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { PAYMENT_METHOD_LABELS, Sale } from '../../core/models';
import { Dialog } from '../../shared/dialog';
import { Icon } from '../../shared/icon';
import { ListPages, paged } from '../../shared/paged';
import { ThermalTicket } from '../../shared/thermal-ticket';
import { PageHeader } from '../../shared/ui/page-header';
import { UiAlert, UiEmptyState, UiField, UiSkeleton } from '../../shared/ui/primitives';

@Component({
  selector: 'gf-sales-history',
  imports: [
    FormsModule,
    RouterLink,
    Dialog,
    Icon,
    ListPages,
    PageHeader,
    ThermalTicket,
    UiAlert,
    UiEmptyState,
    UiField,
    UiSkeleton,
  ],
  template: `
    <gf-page-header title="Histórico de vendas" description="Consulte, reimprima e anule vendas.">
      <div actions class="sales-actions">
        <a class="secondary inline-flex items-center gap-1.5 no-underline" routerLink="/vendas"
          ><gf-icon name="bag" /> POS</a
        >
      </div>
    </gf-page-header>

    <section class="panel" aria-label="Vendas do dia">
      <label class="sales-search">
        Dia
        <input
          gfField
          type="date"
          name="day"
          [max]="todayDate"
          [ngModel]="day()"
          (ngModelChange)="changeDay($event)"
        />
      </label>
      @if (notice()) {
        <gf-alert tone="success">{{ notice() }}</gf-alert>
      }
      @if (error()) {
        <gf-alert tone="danger">{{ error() }}</gf-alert>
      }
      @if (loading()) {
        <p class="sr-only" role="status">A carregar vendas.</p>
        <div aria-hidden="true">
          <gf-skeleton width="half" />
          <gf-skeleton class="mt-4" />
          <gf-skeleton class="mt-2" />
          <gf-skeleton class="mt-2" width="three-quarters" />
        </div>
      } @else if (sales().length) {
        <p class="sales-due">
          <span>Total do dia ({{ activeCount() }} vendas)</span>
          <strong>{{ euros(dayTotal()) }}</strong>
        </p>
        <ul class="sales-families">
          @for (sale of pages.items(); track sale.id) {
            <li class="sales-history-row">
              <div class="sales-line-name">
                <strong>{{ time(sale.createdAt) }} · {{ sale.reference }}</strong>
                <small>
                  {{ sale.patientName ?? 'Cliente final' }} · {{ methodLabels[sale.method] }}
                </small>
                <small>{{ summary(sale) }}</small>
                @if (sale.voidedAt) {
                  <small class="sales-voided">Anulada: {{ sale.voidReason }}</small>
                }
              </div>
              <strong [class.sales-voided]="sale.voidedAt">{{ euros(sale.total) }}</strong>
              <div class="sales-history-actions">
                <button type="button" class="text-button" (click)="ticket.set(sale)">
                  Reimprimir
                </button>
                @if (canVoid() && !sale.voidedAt) {
                  <button type="button" class="text-button" (click)="startVoid(sale)">
                    Anular
                  </button>
                }
              </div>
            </li>
          }
        </ul>
        <gf-list-pages [list]="pages" label="Páginas de vendas" />
      } @else if (!error()) {
        <gf-empty-state title="Não há vendas neste dia" />
      }
    </section>

    @if (voiding(); as sale) {
      <gf-dialog title="Anular venda" [busy]="busy()" (closed)="voiding.set(null)">
        <p>
          Venda {{ sale.reference }}, de {{ euros(sale.total) }}. O valor sai da caixa de hoje, em
          {{ methodLabels[sale.method] }}.
        </p>
        <label>
          Motivo
          <input
            gfField
            type="text"
            name="reason"
            maxlength="500"
            required
            [ngModel]="reason()"
            (ngModelChange)="reason.set($event)"
          />
        </label>
        <div class="form-actions mt-6">
          <button type="button" class="secondary" [disabled]="busy()" (click)="voiding.set(null)">
            Cancelar
          </button>
          <button
            type="button"
            class="primary"
            [disabled]="busy() || !reason().trim()"
            (click)="confirmVoid(sale)"
          >
            {{ busy() ? 'A anular…' : 'Anular venda' }}
          </button>
        </div>
      </gf-dialog>
    }
    @if (ticket(); as sale) {
      <gf-thermal-ticket
        type="sale"
        [clinicName]="session.user()?.clinicName || 'GabineteFlow'"
        [date]="dateTime(sale.createdAt)"
        [operator]="session.user()?.name || 'Operador'"
        [patientName]="sale.patientName ?? ''"
        [amount]="sale.total"
        [paymentMethod]="sale.method"
        [sale]="sale"
        (closed)="ticket.set(null)"
      />
    }
  `,
  styleUrl: './sales.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SalesHistory implements OnInit {
  private readonly api = inject(ClinicApi);
  protected readonly session = inject(Session);

  protected readonly euros = euros;
  protected readonly methodLabels = PAYMENT_METHOD_LABELS;
  protected readonly todayDate = today(this.session.timeZone());
  protected readonly day = signal(this.todayDate);
  protected readonly sales = signal<Sale[]>([]);
  protected readonly loading = signal(true);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly ticket = signal<Sale | null>(null);
  protected readonly voiding = signal<Sale | null>(null);
  protected readonly reason = signal('');
  protected readonly pages = paged(() => this.sales(), { resetWhen: () => this.day() });
  protected readonly canVoid = computed(() => this.session.isAdmin());
  private readonly active = computed(() => this.sales().filter((x) => !x.voidedAt));
  protected readonly activeCount = computed(() => this.active().length);
  protected readonly dayTotal = computed(() =>
    this.active().reduce((sum, sale) => sum + sale.total, 0),
  );
  private loadVersion = 0;

  ngOnInit(): void {
    void this.load();
  }

  protected changeDay(day: string): void {
    if (!day) return;
    this.day.set(day);
    this.notice.set('');
    void this.load();
  }

  protected async load(): Promise<void> {
    const version = ++this.loadVersion;
    this.loading.set(true);
    this.error.set('');
    try {
      const sales = await firstValueFrom(this.api.sales(this.day()));
      if (version === this.loadVersion) this.sales.set(sales);
    } catch (error) {
      if (version === this.loadVersion) {
        this.sales.set([]);
        this.error.set(errorMessage(error));
      }
    } finally {
      if (version === this.loadVersion) this.loading.set(false);
    }
  }

  protected startVoid(sale: Sale): void {
    this.reason.set('');
    this.notice.set('');
    this.error.set('');
    this.voiding.set(sale);
  }

  protected async confirmVoid(sale: Sale): Promise<void> {
    const reason = this.reason().trim();
    if (this.busy() || !reason) return;
    this.busy.set(true);
    try {
      await firstValueFrom(this.api.voidSale(sale.id, reason));
      this.notice.set(`Venda ${sale.reference} anulada.`);
      this.voiding.set(null);
      await this.load();
    } catch (error) {
      this.voiding.set(null);
      // Reloads first, because loading clears the message: the refusal must stay visible.
      await this.load();
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  protected time(instant: string): string {
    return new Date(instant).toLocaleTimeString('pt-PT', {
      timeZone: this.session.timeZone(),
      hour: '2-digit',
      minute: '2-digit',
    });
  }

  protected dateTime(instant: string): string {
    return new Date(instant).toLocaleString('pt-PT', { timeZone: this.session.timeZone() });
  }

  protected summary(sale: Sale): string {
    return sale.lines.map((line) => `${line.quantity} x ${line.name}`).join(', ');
  }
}
