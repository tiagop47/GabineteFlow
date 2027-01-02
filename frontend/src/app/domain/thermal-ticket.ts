import { UiButton } from '../shared/ui/primitives';
import { Branding } from '../core/branding';
import {
  ChangeDetectionStrategy,
  Component,
  CSP_NONCE,
  DestroyRef,
  ElementRef,
  HostListener,
  OnInit,
  computed,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { DOCUMENT } from '@angular/common';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Session } from '../core/auth';
import { ClinicApi } from '../core/clinic-api';
import { euros } from '../core/format';
import {
  CashRegisterSummary,
  CashReconciliationReport,
  PaymentMethod,
  PAYMENT_METHOD_LABELS,
  Sale,
  Workspace,
} from '../core/models';
import { Dialog } from '../shared/dialog';
import { Icon } from '../shared/icon';
import { qrSvgGeometry, type QrSvgGeometry } from '../shared/qr/qr-svg';

const BOOKING_QR_MARGIN = 2;

/** Builds the QR footer for the ticket, or null when the URL is unusable or too long for a QR. */
function bookingQrGeometry(
  raw: string | null | undefined,
): (QrSvgGeometry & { url: string }) | null {
  const value = raw?.trim() ?? '';
  if (!value) return null;
  let parsed: URL;
  try {
    parsed = new URL(value);
  } catch {
    return null;
  }
  if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') return null;
  try {
    return { ...qrSvgGeometry(parsed.href, BOOKING_QR_MARGIN), url: parsed.href };
  } catch {
    return null;
  }
}

@Component({
  selector: 'gf-thermal-ticket',
  imports: [UiButton, Dialog, Icon],
  templateUrl: './thermal-ticket.html',
  styles: [
    `
      /* Thermal receipt on 80mm paper: the 10–11px sizes below are print-only and exempt
         from the 12px screen floor checked by scripts/contrast-audit.mjs. */
      .ticket-actions {
        display: flex;
        justify-content: flex-end;
        gap: 12px;
        flex-wrap: wrap;
        margin-bottom: 16px;
      }
      .thermal-receipt-container {
        display: flex;
        justify-content: center;
        background: var(--color-subtle);
        padding: 1rem;
        border-radius: 8px;
      }
      .thermal-receipt {
        background: white;
        width: var(--ticket-width, 80mm);
        max-width: none;
        box-sizing: border-box;
        padding: 2mm;
        box-shadow: 0 4px 12px rgba(0, 0, 0, 0.15);
        font-family: 'Courier New', Courier, monospace;
        font-size: 12px;
        line-height: 1.3;
        color: black;
        overflow-wrap: anywhere;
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
      .receipt-qr-heading {
        font-size: 11px;
        font-weight: bold;
        margin: 4px 0 2px;
      }
      .receipt-qr {
        display: flex;
        justify-content: center;
        margin: 2px 0;
      }
      .receipt-qr-url {
        font-size: 10px;
        text-align: center;
        overflow-wrap: anywhere;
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
          width: var(--ticket-width, 80mm) !important;
          box-shadow: none !important;
          padding: 2mm !important;
          font-size: 12px !important;
        }
      }
    `,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ThermalTicket implements OnInit {
  private readonly api = inject(ClinicApi);
  private readonly session = inject(Session);
  private readonly element = inject(ElementRef<HTMLElement>);
  private readonly document = inject(DOCUMENT);
  private readonly styleNonce = inject(CSP_NONCE);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly paperWidthMm = signal<number | null>(null);
  private readonly workspaceData = signal<Workspace | null>(null);
  protected readonly preparing = signal(false);
  protected readonly printError = signal('');
  private pageStyle: HTMLStyleElement | null = null;

  constructor() {
    this.destroyRef.onDestroy(() => this.pageStyle?.remove());
  }

  ngOnInit(): void {
    this.api
      .workspace()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (workspace) => {
          this.workspaceData.set(workspace);
          const width = workspace.ticketWidthMm ?? 80;
          if (!Number.isInteger(width) || width < 40 || width > 210) {
            this.printError.set(
              'O formato do talão deste gabinete é inválido. Corrija-o em Configuração.',
            );
            return;
          }
          this.paperWidthMm.set(width);
        },
        error: () =>
          this.printError.set(
            'Não foi possível carregar o formato do gabinete. Feche e volte a abrir o talão.',
          ),
      });
  }

  @HostListener('window:beforeprint')
  protected preparePage(): void {
    const width = this.paperWidthMm();
    const ticket = this.element.nativeElement.querySelector(
      '#printable-ticket',
    ) as HTMLElement | null;
    if (width === null || !ticket) return;
    // Measure at the same physical width, padding and typography used by print media.
    ticket.style.setProperty('--ticket-width', `${width}mm`);
    const height = Math.max(
      20,
      Math.ceil(
        (Math.max(ticket.scrollHeight, ticket.getBoundingClientRect().height) * 25.4) / 96,
      ) + 2,
    );
    this.pageStyle ??= this.document.createElement('style');
    if (this.styleNonce) this.pageStyle.nonce = this.styleNonce;
    this.pageStyle.textContent = `@page thermal-ticket { size: ${width}mm ${height}mm; margin: 0; }
      @media print { gf-thermal-ticket dialog[open] { width: ${width}mm !important; max-width: none !important; } }`;
    if (!this.pageStyle.isConnected) this.document.head.append(this.pageStyle);
  }
  readonly type = input.required<'payment' | 'sale' | 'cash-summary' | 'cash-close'>();
  readonly clinicName = input.required<string>();
  readonly date = input.required<string>();
  readonly operator = input.required<string>();

  // Payment inputs
  readonly patientName = input<string>('');
  readonly serviceName = input<string>('');
  readonly amount = input<number>(0);
  readonly paymentMethod = input<PaymentMethod>('Cash');
  readonly notes = input<string>('');

  // Cash summary inputs
  readonly sale = input<Sale | null>(null);
  readonly summary = input<CashRegisterSummary | null>(null);
  readonly reconciliation = input<CashReconciliationReport | null>(null);

  /** Optional public booking page URL; a QR code footer is printed when it is a valid http(s) URL. */
  readonly bookingUrl = input<string | null>(null);

  protected readonly branding = inject(Branding);
  protected readonly euros = euros;
  readonly closed = output<void>();

  // Sale tickets advertise online booking when the workspace exposes a slug for the active clinic.
  private readonly autoBookingUrl = computed(() => {
    if (this.type() !== 'sale') return null;
    const workspace = this.workspaceData();
    const clinicId = this.session.establishmentId() ?? this.session.user()?.clinicId;
    const slug = workspace?.publicBookingSlug?.trim();
    if (!workspace || !clinicId || workspace.id !== clinicId || !slug) return null;
    return `${window.location.origin}/marcar/${encodeURIComponent(slug)}`;
  });

  protected readonly bookingQr = computed(() =>
    bookingQrGeometry(this.bookingUrl() ?? this.autoBookingUrl()),
  );

  ticketTitle() {
    if (this.type() === 'cash-summary') return 'Resumo de caixa';
    if (this.type() === 'cash-close') return 'Fecho de caixa';
    return 'Talão de Recebimento';
  }

  paymentMethodLabel() {
    return PAYMENT_METHOD_LABELS[this.paymentMethod()] || this.paymentMethod();
  }

  async print(): Promise<void> {
    if (this.paperWidthMm() === null || this.preparing()) return;
    this.preparing.set(true);
    try {
      await this.document.fonts?.ready;
      if (this.destroyRef.destroyed) return;
      this.preparePage();
      window.print();
    } finally {
      this.preparing.set(false);
    }
  }
}
