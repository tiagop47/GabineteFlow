import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  OnInit,
  computed,
  effect,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { UnsavedLeaveDialog } from '../../shared/unsaved-leave-dialog';
import { HttpErrorResponse } from '@angular/common/http';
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
import {
  UiAlert,
  UiButton,
  UiCard,
  UiEmptyState,
  UiField,
  UiSkeleton,
} from '../../shared/ui/primitives';

@Component({
  selector: 'gf-sales-history',
  imports: [
    UnsavedLeaveDialog,
    UiCard,
    FormsModule,
    RouterLink,
    Dialog,
    Icon,
    ListPages,
    PageHeader,
    ThermalTicket,
    UiAlert,
    UiButton,
    UiEmptyState,
    UiField,
    UiSkeleton,
  ],
  template: `
    <gf-page-header title="Histórico de vendas" description="Consulte, reimprima e anule vendas.">
      <div actions class="sales-actions">
        <a
          gfButton
          variant="secondary"
          class="inline-flex items-center gap-1.5 no-underline"
          routerLink="/vendas"
          ><gf-icon name="bag" /> POS</a
        >
      </div>
    </gf-page-header>

    <section
      gfCard
      class="p-6 print:m-0! print:border-none! print:bg-transparent! print:p-0! print:shadow-none! compact:p-4.5"
      aria-label="Vendas do dia"
    >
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
        <div class="mb-4 flex flex-wrap items-center gap-3">
          <gf-alert tone="danger" class="min-w-0 flex-1">{{ error() }}</gf-alert>
          <button gfButton variant="secondary" [disabled]="loading()" (click)="load()">
            {{ loading() ? 'A tentar…' : 'Tentar novamente' }}
          </button>
        </div>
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
          <span
            >Total do dia ({{ activeCount() }} {{ activeCount() === 1 ? 'venda' : 'vendas' }})</span
          >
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
                <button type="button" gfButton variant="quiet" (click)="ticket.set(sale)">
                  Reimprimir
                </button>
                @if (canVoid() && !sale.voidedAt) {
                  <button type="button" gfButton variant="quiet" (click)="startVoid(sale)">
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
      <gf-dialog title="Anular venda" [busy]="busy()" (closed)="requestCloseVoidDialog()">
        <form (ngSubmit)="confirmVoid(sale)">
          @if (voidStatus(); as status) {
            <gf-alert [tone]="sale.voidedAt ? 'success' : 'warning'">{{ status }}</gf-alert>
          } @else {
            <p>
              Venda {{ sale.reference }}, de {{ euros(sale.total) }}. O valor sai da caixa de hoje,
              em {{ methodLabels[sale.method] }}.
            </p>
          }
          <label>
            Motivo
            <input
              gfField
              type="text"
              name="reason"
              maxlength="500"
              required
              [readOnly]="busy() || !!voidStatus()"
              [ngModel]="reason()"
              (ngModelChange)="reason.set($event)"
              [attr.aria-describedby]="voidError() ? 'void-sale-error' : null"
            />
          </label>
          @if (voidError()) {
            <gf-alert id="void-sale-error" tone="danger" class="mt-4">{{ voidError() }}</gf-alert>
          }
          <div
            class="mt-6 flex justify-end gap-2.5 border-t border-line pt-5 print:hidden! compact:flex-wrap compact:[&_button]:flex-1"
          >
            <button
              #cancelVoidButton
              gfButton
              variant="secondary"
              [disabled]="busy()"
              (click)="requestCloseVoidDialog()"
            >
              {{ voidStatus() ? 'Fechar' : 'Cancelar' }}
            </button>
            @if (!voidStatus()) {
              <button
                gfButton
                type="submit"
                variant="danger"
                [disabled]="busy() || !reason().trim()"
              >
                {{ busy() ? 'A anular…' : 'Anular venda' }}
              </button>
            }
          </div>
        </form>
      </gf-dialog>
      @if (confirmVoidDiscard()) {
        <gf-dialog
          title="Descartar motivo?"
          [busy]="busy()"
          (closed)="confirmVoidDiscard.set(false)"
        >
          <p class="m-0">O motivo da anulação ainda não foi guardado e será perdido.</p>
          <div
            class="mt-6 flex justify-end gap-2.5 border-t border-line pt-5 print:hidden! compact:flex-wrap compact:[&_button]:flex-1"
          >
            <button
              gfButton
              variant="secondary"
              type="button"
              [disabled]="busy()"
              (click)="confirmVoidDiscard.set(false)"
            >
              Continuar a editar
            </button>
            <button
              gfButton
              variant="danger"
              type="button"
              [disabled]="busy()"
              (click)="discardVoidDialog()"
            >
              Descartar e fechar
            </button>
          </div>
        </gf-dialog>
      }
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
    <gf-unsaved-leave-dialog [departure]="departure" />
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
  protected readonly confirmVoidDiscard = signal(false);
  protected readonly departure = new DraftDeparture();

  hasUnsavedChanges(): boolean {
    return this.voiding() !== null && this.reason().length > 0;
  }

  requestLeaveConfirmation() {
    return this.departure.request();
  }

  protected readonly reason = signal('');
  protected readonly voidError = signal('');
  private readonly cancelVoidButton = viewChild<ElementRef<HTMLButtonElement>>('cancelVoidButton');
  protected readonly pages = paged(() => this.sales(), { resetWhen: () => this.day() });
  private readonly voidAccessDenied = signal(false);
  private readonly voidTargetMissing = signal(false);
  protected readonly canVoid = computed(() => this.session.isAdmin() && !this.voidAccessDenied());
  protected readonly voidStatus = computed(() => {
    const sale = this.voiding();
    if (!sale) return '';
    if (sale.voidedAt) return `A venda ${sale.reference} já está anulada.`;
    if (this.voidTargetMissing()) return 'A venda deixou de estar disponível neste dia.';
    if (!this.canVoid()) return 'Já não tem permissão para anular vendas.';
    return '';
  });
  private readonly active = computed(() => this.sales().filter((x) => !x.voidedAt));
  protected readonly activeCount = computed(() => this.active().length);
  protected readonly dayTotal = computed(() =>
    this.active().reduce((sum, sale) => sum + sale.total, 0),
  );
  private loadVersion = 0;

  constructor() {
    effect(() => {
      this.cancelVoidButton()?.nativeElement.focus();
    });
  }

  ngOnInit(): void {
    void this.load();
  }

  protected changeDay(day: string): void {
    if (!day || day === this.day()) return;
    this.day.set(day);
    this.notice.set('');
    this.error.set('');
    void this.load();
  }

  protected async load(): Promise<Sale[] | null> {
    const version = ++this.loadVersion;
    this.loading.set(true);
    try {
      const sales = await firstValueFrom(this.api.sales(this.day()));
      if (version !== this.loadVersion) return null;
      this.sales.set(sales);
      this.error.set('');
      return sales;
    } catch (error) {
      if (version === this.loadVersion) {
        this.sales.set([]);
        this.error.set(errorMessage(error));
      }
      return null;
    } finally {
      if (version === this.loadVersion) this.loading.set(false);
    }
  }

  protected startVoid(sale: Sale): void {
    this.reason.set('');
    this.voidError.set('');
    this.notice.set('');
    this.voidTargetMissing.set(false);
    this.confirmVoidDiscard.set(false);
    this.voiding.set(sale);
  }

  protected requestCloseVoidDialog(): void {
    if (this.busy()) return;
    if (!this.voidStatus() && this.reason().trim()) {
      this.confirmVoidDiscard.set(true);
      return;
    }
    this.closeVoidDialog();
  }

  protected discardVoidDialog(): void {
    if (this.busy()) return;
    this.confirmVoidDiscard.set(false);
    this.closeVoidDialog();
  }

  protected closeVoidDialog(): void {
    if (this.busy()) return;
    this.voiding.set(null);
    this.voidError.set('');
  }

  protected async confirmVoid(sale: Sale): Promise<void> {
    const reason = this.reason().trim();
    if (this.busy() || !reason || this.voidStatus() || this.voiding()?.id !== sale.id) return;
    this.busy.set(true);
    this.voidError.set('');
    try {
      await firstValueFrom(this.api.voidSale(sale.id, reason));
      this.notice.set(`Venda ${sale.reference} anulada.`);
      this.reason.set('');
      this.voidError.set('');
      this.voiding.set(null);
      await this.load();
    } catch (error) {
      this.voidError.set(errorMessage(error));
      if (error instanceof HttpErrorResponse && error.status === 403) {
        this.voidAccessDenied.set(true);
      }
      const refreshed = await this.load();
      if (refreshed) {
        const latest = refreshed.find((item) => item.id === sale.id);
        if (latest) this.voiding.set(latest);
        else this.voidTargetMissing.set(true);
        if (latest?.voidedAt) this.voidError.set('');
      }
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
    return saleTicketDate(instant, this.session.timeZone());
  }

  protected summary(sale: Sale): string {
    return sale.lines.map((line) => `${line.quantity} x ${line.name}`).join(', ');
  }
}

export function saleTicketDate(instant: string, timeZone: string): string {
  return new Date(instant).toLocaleString('pt-PT', { timeZone });
}
