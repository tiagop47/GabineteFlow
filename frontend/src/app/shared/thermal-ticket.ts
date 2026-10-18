import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { CommonModule } from '@angular/common';
import {
  CashRegisterSummary,
  CashReconciliationReport,
  PaymentMethod,
  PAYMENT_METHOD_LABELS,
} from '../core/models';
import { Dialog } from './dialog';
import { Icon } from './icon';

@Component({
  selector: 'gf-thermal-ticket',
  imports: [CommonModule, Dialog, Icon],
  template: `
    <gf-dialog [title]="ticketTitle()" (closed)="closed.emit()">
      <div class="ticket-actions no-print mb-3 d-flex gap-2 justify-content-end">
        <button
          type="button"
          class="btn btn-primary d-inline-flex align-items-center gap-2"
          (click)="print()"
        >
          <gf-icon name="printer" /> Imprimir Talão
        </button>
        <button type="button" class="btn btn-outline-secondary" (click)="closed.emit()">
          Fechar
        </button>
      </div>

      <!-- Thermal Receipt Preview (80mm / 58mm style) -->
      <div class="thermal-receipt-container">
        <div class="thermal-receipt" id="printable-ticket">
          <div class="receipt-header">
            <div class="receipt-clinic">{{ clinicName() }}</div>
            <div class="receipt-subtitle">Comprovativo Operacional</div>
            <div class="receipt-divider">================================</div>
          </div>

          <div class="receipt-meta">
            <div>Data/Hora: {{ date() }}</div>
            <div>Operador: {{ operator() }}</div>
          </div>
          <div class="receipt-divider">--------------------------------</div>

          @if (type() === 'payment') {
            <div class="receipt-body">
              <div class="receipt-row bold">
                <span>PACIENTE:</span>
                <span>{{ patientName() }}</span>
              </div>
              <div class="receipt-row">
                <span>SERVIÇO:</span>
                <span>{{ serviceName() }}</span>
              </div>
              <div class="receipt-row">
                <span>MÉTODO:</span>
                <span>{{ paymentMethodLabel() }}</span>
              </div>
              @if (notes()) {
                <div class="receipt-notes">Obs: {{ notes() }}</div>
              }
              <div class="receipt-divider">--------------------------------</div>
              <div class="receipt-total-row">
                <span>TOTAL PAGO:</span>
                <span class="total-amount">{{ amount() | number: '1.2-2' }} €</span>
              </div>
            </div>
          } @else if (type() === 'cash-close' && summary()) {
            <div class="receipt-body">
              <div class="receipt-title-center bold">*** FECHO DE CAIXA DIÁRIO ***</div>
              <div class="receipt-divider">--------------------------------</div>
              <div class="receipt-row">
                <span>Fundo de Maneio:</span>
                <span>{{ summary()!.totalFloat | number: '1.2-2' }} €</span>
              </div>
              <div class="receipt-row">
                <span>Entradas Numerário:</span>
                <span>{{ summary()!.totalCashIncome | number: '1.2-2' }} €</span>
              </div>
              <div class="receipt-row">
                <span>Multibanco / TPA:</span>
                <span>{{ summary()!.totalCardIncome | number: '1.2-2' }} €</span>
              </div>
              <div class="receipt-row">
                <span>MB Way:</span>
                <span>{{ summary()!.totalMbWayIncome | number: '1.2-2' }} €</span>
              </div>
              <div class="receipt-row">
                <span>Transferência:</span>
                <span>{{ summary()!.totalBankTransferIncome | number: '1.2-2' }} €</span>
              </div>
              <div class="receipt-row">
                <span>Outros Recebimentos:</span>
                <span>{{ summary()!.totalOtherIncome | number: '1.2-2' }} €</span>
              </div>
              <div class="receipt-divider">--------------------------------</div>
              <div class="receipt-row bold">
                <span>TOTAL RECEBIDO:</span>
                <span>{{ summary()!.totalIncome | number: '1.2-2' }} €</span>
              </div>
              @if (summary()!.totalExpense > 0) {
                <div class="receipt-row text-danger">
                  <span>Saídas / Despesas:</span>
                  <span>-{{ summary()!.totalExpense | number: '1.2-2' }} €</span>
                </div>
              }
              @if (summary()!.totalWithdrawal > 0) {
                <div class="receipt-row text-danger">
                  <span>Sangrias / Retiradas:</span>
                  <span>-{{ summary()!.totalWithdrawal | number: '1.2-2' }} €</span>
                </div>
              }
              <div class="receipt-divider">================================</div>
              <div class="receipt-total-row">
                <span>SALDO GAVETA ESPERADO:</span>
                <span class="total-amount"
                  >{{ summary()!.expectedCashDrawer | number: '1.2-2' }} €</span
                >
              </div>

              @if (reconciliation(); as rec) {
                <div class="receipt-divider mt-2">--------------------------------</div>
                <div class="receipt-title-center bold">AUDITORIA / CONFERÊNCIA XD</div>
                @if (rec.xdConnected) {
                  <div class="receipt-row">
                    <span>Total Faturado XD:</span>
                    <span>{{ rec.xdTotal | number: '1.2-2' }} €</span>
                  </div>
                  <div class="receipt-row bold">
                    <span>Diferença:</span>
                    <span>{{ rec.difference | number: '1.2-2' }} €</span>
                  </div>
                  @if (rec.difference === 0 && rec.xdConnected) {
                    <div class="receipt-notes text-center bold">[ CAIXA E XD RECONCILIADOS ]</div>
                  }
                } @else {
                  <div class="receipt-notes">Faturação XD indisponível para conferência.</div>
                }
              }
            </div>
          }

          <div class="receipt-footer">
            <div class="receipt-divider">================================</div>
            <div class="legal-notice">
              ESTE DOCUMENTO NÃO SERVE DE FATURA<br />
              Comprovativo operacional de conferência.<br />
              Fatura fiscal emitida via XD Software.
            </div>
            <div class="receipt-divider">--------------------------------</div>
            <div>GabineteFlow · Gestão Clínica</div>
            <div>Obrigado pela preferência</div>
          </div>
        </div>
      </div>
    </gf-dialog>
  `,
  styles: [
    `
      .thermal-receipt-container {
        display: flex;
        justify-content: center;
        background: #f0f2f5;
        padding: 1rem;
        border-radius: 8px;
      }
      .thermal-receipt {
        background: #fff;
        width: 76mm;
        max-width: 100%;
        padding: 6mm 4mm;
        box-shadow: 0 4px 12px rgba(0, 0, 0, 0.15);
        font-family: 'Courier New', Courier, monospace;
        font-size: 13px;
        line-height: 1.3;
        color: #000;
      }
      .receipt-header,
      .receipt-footer {
        text-align: center;
      }
      .receipt-clinic {
        font-size: 16px;
        font-weight: bold;
        text-transform: uppercase;
      }
      .receipt-subtitle {
        font-size: 11px;
        margin-top: 2px;
      }
      .receipt-divider {
        font-size: 11px;
        letter-spacing: -1px;
        margin: 4px 0;
        overflow: hidden;
        white-space: nowrap;
      }
      .receipt-meta {
        font-size: 11px;
        margin-bottom: 4px;
      }
      .receipt-row {
        display: flex;
        justify-content: space-between;
        margin: 3px 0;
      }
      .receipt-total-row {
        display: flex;
        justify-content: space-between;
        font-size: 15px;
        font-weight: bold;
        margin: 6px 0;
      }
      .receipt-title-center {
        text-align: center;
        margin: 4px 0;
      }
      .receipt-notes {
        font-size: 11px;
        font-style: italic;
        margin: 4px 0;
      }
      .legal-notice {
        font-size: 10px;
        line-height: 1.25;
        margin: 5px 0;
        font-weight: bold;
        text-align: center;
        text-transform: uppercase;
      }
      .bold {
        font-weight: bold;
      }
      .total-amount {
        font-size: 16px;
      }

      /* Native thermal printer styles on window.print() */
      @media print {
        :host {
          display: block;
        }
        .thermal-receipt-container {
          background: transparent !important;
          padding: 0 !important;
        }
        .thermal-receipt {
          position: static;
          width: 72mm !important;
          box-shadow: none !important;
          padding: 2mm !important;
          font-size: 12px !important;
        }
        .no-print {
          display: none !important;
        }
      }
    `,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ThermalTicket {
  readonly type = input.required<'payment' | 'cash-close'>();
  readonly clinicName = input.required<string>();
  readonly date = input.required<string>();
  readonly operator = input.required<string>();

  // Payment inputs
  readonly patientName = input<string>('');
  readonly serviceName = input<string>('');
  readonly amount = input<number>(0);
  readonly paymentMethod = input<PaymentMethod>('Cash');
  readonly notes = input<string>('');

  // Cash close inputs
  readonly summary = input<CashRegisterSummary | null>(null);
  readonly reconciliation = input<CashReconciliationReport | null>(null);

  readonly closed = output<void>();

  ticketTitle() {
    return this.type() === 'payment' ? 'Talão de Recebimento' : 'Fecho de Caixa (Ticket Térmico)';
  }

  paymentMethodLabel() {
    return PAYMENT_METHOD_LABELS[this.paymentMethod()] || this.paymentMethod();
  }

  print() {
    window.print();
  }
}
