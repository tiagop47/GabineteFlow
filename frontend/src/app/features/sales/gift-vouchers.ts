import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  OnInit,
  computed,
  effect,
  inject,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { DomSanitizer, SafeHtml } from '@angular/platform-browser';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { firstValueFrom, of } from 'rxjs';
import { ReloadProtection } from '../../core/app-update';
import { Session } from '../../core/auth';
import { dateTimeLabel } from '../../core/clinic-time';
import { OperationTicket, injectClinicOperation } from '../../core/clinic-operation';
import { errorMessage } from '../../core/errors';
import { countLabel, euros } from '../../core/format';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { PAYMENT_METHOD_LABELS, PAYMENT_METHOD_OPTIONS, PaymentMethod } from '../../core/models';
import { Dialog } from '../../shared/dialog';
import { Icon } from '../../shared/icon';
import { LoadError } from '../../shared/load-error';
import { renderQrSvg } from '../../shared/qr/qr-svg';
import { UnsavedLeaveDialog } from '../../shared/unsaved-leave-dialog';
import { PageHeader } from '../../shared/ui/page-header';
import { ToastService } from '../../shared/ui/toast';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import {
  GiftVoucher,
  GiftVoucherStatus,
  GiftVouchersApi,
  IssueGiftVoucher,
} from './gift-vouchers.api';

interface IssueForm {
  amount: string;
  paymentMethod: PaymentMethod;
  recipientName: string;
  buyerName: string;
  validityDays: string;
  notes: string;
}

interface RedeemTarget {
  voucher: GiftVoucher;
  amount: string;
  reference: string;
}

interface VoidTarget {
  voucher: GiftVoucher;
  reason: string;
}

const STATUS_OPTIONS: { value: 'All' | GiftVoucherStatus; label: string }[] = [
  { value: 'All', label: 'Todos' },
  { value: 'Active', label: 'Ativos' },
  { value: 'Redeemed', label: 'Resgatados' },
  { value: 'Expired', label: 'Expirados' },
  { value: 'Voided', label: 'Anulados' },
];

const STATUS_LABELS: Record<GiftVoucherStatus, string> = {
  Active: 'Ativo',
  Redeemed: 'Resgatado',
  Expired: 'Expirado',
  Voided: 'Anulado',
};

const STATUS_TONES: Record<GiftVoucherStatus, 'success' | 'info' | 'neutral' | 'danger'> = {
  Active: 'success',
  Redeemed: 'info',
  Expired: 'neutral',
  Voided: 'danger',
};

const ENTRY_LABELS: Record<GiftVoucher['entries'][number]['kind'], string> = {
  Issue: 'Emissão',
  Redeem: 'Resgate',
  Void: 'Anulação',
};

const SEARCH_DEBOUNCE_MS = 300;
const MAX_AMOUNT = 10000;
const MAX_VALIDITY_DAYS = 3650;
const MAX_VOID_REASON_LENGTH = 300;
const AMOUNT_PATTERN = /^\d+(?:\.\d{1,2})?$/;
const PRINT_ISOLATION_CLASS = 'gf-print-isolated';

function parseCurrencyAmount(raw: string, max: number): number | null {
  const trimmed = raw.trim();
  if (!AMOUNT_PATTERN.test(trimmed)) return null;
  const amount = Number(trimmed);
  if (!Number.isFinite(amount) || amount < 0.01 || amount > max) return null;
  return amount;
}

@Component({
  selector: 'gf-gift-vouchers',
  imports: [
    FormsModule,
    RouterLink,
    Dialog,
    Icon,
    LoadError,
    PageHeader,
    UnsavedLeaveDialog,
    ...UI_PRIMITIVES,
  ],
  templateUrl: './gift-vouchers.html',
  styleUrl: './sales.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class GiftVouchers implements OnInit {
  protected readonly session = inject(Session);
  private readonly api = inject(GiftVouchersApi);
  private readonly toast = inject(ToastService);
  private readonly sanitizer = inject(DomSanitizer);
  private readonly document = inject(DOCUMENT);
  private readonly readOp = injectClinicOperation();
  private readonly mutationOp = injectClinicOperation();
  private readonly destroyRef = inject(DestroyRef);
  private readonly voucherTicket = viewChild<ElementRef<HTMLElement>>('voucherTicket');
  protected readonly departure = new DraftDeparture();

  protected readonly euros = euros;
  protected readonly countLabel = countLabel;
  protected readonly statusOptions = STATUS_OPTIONS;
  protected readonly statusLabels = STATUS_LABELS;
  protected readonly paymentMethods = PAYMENT_METHOD_OPTIONS;
  protected readonly methodLabels = PAYMENT_METHOD_LABELS;
  protected readonly entryLabels = ENTRY_LABELS;

  protected readonly vouchers = signal<GiftVoucher[]>([]);
  protected readonly loading = signal(true);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly warning = signal('');
  protected readonly query = signal('');
  protected readonly statusFilter = signal<'All' | GiftVoucherStatus>('All');
  protected readonly issuing = signal<IssueForm | null>(null);
  protected readonly redeeming = signal<RedeemTarget | null>(null);
  protected readonly voiding = signal<VoidTarget | null>(null);
  protected readonly printing = signal<GiftVoucher | null>(null);
  protected readonly issueError = signal('');
  protected readonly redeemError = signal('');
  protected readonly redeemErrorTone = signal<'danger' | 'warning'>('danger');
  protected readonly voidError = signal('');

  protected readonly printQr = computed<SafeHtml | null>(() => {
    const voucher = this.printing();
    if (!voucher) return null;
    try {
      return this.sanitizer.bypassSecurityTrustHtml(
        renderQrSvg(voucher.code, {
          margin: 2,
          size: 140,
          label: 'QR Code do vale ' + voucher.code,
        }),
      );
    } catch {
      return null;
    }
  });

  private loadVersion = 0;
  private reloadTimer: ReturnType<typeof setTimeout> | null = null;
  private issueAttempt: { fingerprint: string; key: string } | null = null;
  private redeemAttempt: { fingerprint: string; key: string } | null = null;

  constructor() {
    inject(ReloadProtection).register(() => this.hasUnsavedChanges(), this.destroyRef);
    const win = this.document.defaultView;
    const onBeforePrint = () => {
      if (this.printing()) this.preparePrintTicket();
    };
    const onAfterPrint = () => this.releasePrintIsolation();
    win?.addEventListener('beforeprint', onBeforePrint);
    win?.addEventListener('afterprint', onAfterPrint);
    this.destroyRef.onDestroy(() => {
      if (this.reloadTimer !== null) clearTimeout(this.reloadTimer);
      win?.removeEventListener('beforeprint', onBeforePrint);
      win?.removeEventListener('afterprint', onAfterPrint);
      this.releasePrintIsolation();
    });

    let lastContextEpoch = this.session.contextEpoch();
    effect(() => {
      const epoch = this.session.contextEpoch();
      if (epoch === lastContextEpoch) return;
      lastContextEpoch = epoch;
      untracked(() => {
        this.resetForContextSwitch();
        void this.load();
      });
    });
  }

  ngOnInit(): void {
    void this.load();
  }

  private resetForContextSwitch(): void {
    if (this.reloadTimer !== null) {
      clearTimeout(this.reloadTimer);
      this.reloadTimer = null;
    }
    this.mutationOp.invalidate();
    this.busy.set(false);
    this.issuing.set(null);
    this.redeeming.set(null);
    this.voiding.set(null);
    this.closePrint();
    this.issueAttempt = null;
    this.redeemAttempt = null;
    this.issueError.set('');
    this.redeemError.set('');
    this.redeemErrorTone.set('danger');
    this.voidError.set('');
    this.notice.set('');
    this.warning.set('');
  }

  private hasUnsavedIssue(issue: IssueForm | null): boolean {
    return (
      issue !== null &&
      (issue.amount.trim() !== '' ||
        issue.recipientName.trim() !== '' ||
        issue.buyerName.trim() !== '' ||
        issue.notes.trim() !== '' ||
        issue.validityDays.trim() !== '180')
    );
  }

  hasUnsavedChanges(): boolean {
    if (this.busy() || this.hasUnsavedIssue(this.issuing())) return true;
    const redeem = this.redeeming();
    if (
      redeem &&
      (redeem.reference.trim() !== '' ||
        (redeem.amount.trim() !== '' && Number(redeem.amount) !== redeem.voucher.remainingAmount))
    ) {
      return true;
    }
    const voiding = this.voiding();
    return voiding !== null && voiding.reason.trim() !== '';
  }

  requestLeaveConfirmation() {
    if (this.busy()) {
      this.toast.show('Aguarde o fim da gravação', { duration: 4000 });
      return of(false);
    }
    return this.departure.request();
  }

  protected changeQuery(value: unknown): void {
    this.query.set(value === null || value === undefined ? '' : String(value));
    if (this.reloadTimer !== null) clearTimeout(this.reloadTimer);
    this.reloadTimer = setTimeout(() => void this.load(), SEARCH_DEBOUNCE_MS);
  }

  protected changeStatus(value: 'All' | GiftVoucherStatus): void {
    if (value === this.statusFilter()) return;
    this.statusFilter.set(value);
    void this.load();
  }

  protected async load(): Promise<GiftVoucher[] | null> {
    const ticket = this.readOp.begin();
    const version = ++this.loadVersion;
    this.loading.set(true);
    try {
      const vouchers = await firstValueFrom(
        this.api.list(
          this.query().trim(),
          this.statusFilter() === 'All' ? '' : this.statusFilter(),
        ),
      );
      if (!ticket.current() || version !== this.loadVersion) return null;
      this.vouchers.set(vouchers);
      this.error.set('');
      return vouchers;
    } catch (error) {
      if (ticket.current() && version === this.loadVersion) {
        this.vouchers.set([]);
        this.error.set(errorMessage(error));
      }
      return null;
    } finally {
      if (version === this.loadVersion) this.loading.set(false);
    }
  }

  protected canRedeem(voucher: GiftVoucher): boolean {
    return voucher.status === 'Active' && voucher.remainingAmount > 0;
  }

  protected canVoid(voucher: GiftVoucher): boolean {
    return (
      this.session.isAdmin() &&
      voucher.status === 'Active' &&
      voucher.remainingAmount === voucher.initialAmount
    );
  }

  protected statusTone(status: GiftVoucherStatus) {
    return STATUS_TONES[status];
  }

  protected dateTime(instant: string): string {
    return dateTimeLabel(instant, this.session.timeZone());
  }

  protected expiryLabel(voucher: GiftVoucher): string {
    return voucher.expiresAtUtc
      ? `Validade ${this.dateTime(voucher.expiresAtUtc)}`
      : 'Sem validade';
  }

  protected openIssue(): void {
    this.issueError.set('');
    this.notice.set('');
    this.warning.set('');
    this.issueAttempt = null;
    this.issuing.set({
      amount: '',
      paymentMethod: 'Cash',
      recipientName: '',
      buyerName: '',
      validityDays: '180',
      notes: '',
    });
  }

  protected updateIssue(field: keyof IssueForm, value: unknown): void {
    const text = value === null || value === undefined ? '' : String(value);
    this.issuing.update((form) => (form ? ({ ...form, [field]: text } as IssueForm) : form));
  }

  protected requestCloseIssue(): void {
    if (this.busy()) return;
    this.issuing.set(null);
    this.issueError.set('');
  }

  private issuePayload(form: IssueForm): IssueGiftVoucher | null {
    const amount = parseCurrencyAmount(form.amount, MAX_AMOUNT);
    if (amount === null) return null;
    const validity = form.validityDays.trim();
    const validityDays = validity === '' ? null : Number(validity);
    if (
      validityDays !== null &&
      (!Number.isInteger(validityDays) || validityDays < 1 || validityDays > MAX_VALIDITY_DAYS)
    ) {
      return null;
    }
    return {
      amount,
      paymentMethod: form.paymentMethod,
      recipientName: form.recipientName.trim() || null,
      buyerName: form.buyerName.trim() || null,
      notes: form.notes.trim() || null,
      validityDays,
      patientId: null,
    };
  }

  protected async confirmIssue(): Promise<void> {
    const form = this.issuing();
    if (!form || this.busy()) return;
    const payload = this.issuePayload(form);
    if (!payload) {
      this.issueError.set(
        'Indique um montante entre 0,01 € e 10 000 € (até 2 casas decimais) e uma validade até 3650 dias.',
      );
      return;
    }
    const fingerprint = JSON.stringify(payload);
    if (this.issueAttempt?.fingerprint !== fingerprint) {
      this.issueAttempt = { fingerprint, key: crypto.randomUUID() };
    }
    const key = this.issueAttempt.key;
    this.busy.set(true);
    this.issueError.set('');
    const ticket = this.mutationOp.begin();
    try {
      const voucher = await firstValueFrom(this.api.issue(payload, key));
      if (!ticket.current()) return;
      this.issueAttempt = null;
      this.issuing.set(null);
      this.printing.set(voucher);
      this.toast.show(`Vale ${voucher.code} emitido.`, { tone: 'success' });
      await this.load();
    } catch (error) {
      if (ticket.current()) this.issueError.set(errorMessage(error));
    } finally {
      if (ticket.ownsBusy()) this.busy.set(false);
    }
  }

  protected openRedeem(voucher: GiftVoucher): void {
    this.redeemError.set('');
    this.redeemErrorTone.set('danger');
    this.notice.set('');
    this.warning.set('');
    this.redeemAttempt = null;
    this.redeeming.set({
      voucher,
      amount: String(voucher.remainingAmount),
      reference: '',
    });
  }

  protected updateRedeem(field: 'amount' | 'reference', value: unknown): void {
    const text = value === null || value === undefined ? '' : String(value);
    this.redeeming.update((target) => (target ? { ...target, [field]: text } : target));
  }

  protected requestCloseRedeem(): void {
    if (this.busy()) return;
    this.redeeming.set(null);
    this.redeemError.set('');
    this.redeemErrorTone.set('danger');
  }

  private redeemPayload(target: RedeemTarget): { amount: number; reference: string | null } | null {
    const amount = parseCurrencyAmount(target.amount, target.voucher.remainingAmount);
    if (amount === null) return null;
    return { amount, reference: target.reference.trim() || null };
  }

  protected async confirmRedeem(): Promise<void> {
    const target = this.redeeming();
    if (!target || this.busy()) return;
    const parsed = this.redeemPayload(target);
    if (!parsed) {
      this.redeemErrorTone.set('danger');
      this.redeemError.set(
        `Indique um montante entre 0,01 € e ${euros(target.voucher.remainingAmount)}, com até 2 casas decimais.`,
      );
      return;
    }
    const body = { ...parsed, version: target.voucher.version };
    const fingerprint = JSON.stringify({
      voucherId: target.voucher.id,
      amount: parsed.amount,
      reference: parsed.reference,
    });
    if (this.redeemAttempt?.fingerprint !== fingerprint) {
      this.redeemAttempt = { fingerprint, key: crypto.randomUUID() };
    }
    const key = this.redeemAttempt.key;
    this.busy.set(true);
    this.redeemError.set('');
    this.redeemErrorTone.set('danger');
    const ticket = this.mutationOp.begin();
    try {
      await firstValueFrom(this.api.redeem(target.voucher.id, body, key));
      if (!ticket.current()) return;
      this.redeemAttempt = null;
      this.redeeming.set(null);
      this.toast.show(
        `Resgate de ${euros(parsed.amount)} registado no vale ${target.voucher.code}.`,
        {
          tone: 'success',
        },
      );
      await this.load();
    } catch (error) {
      await this.handleRedeemFailure(target, error, ticket);
    } finally {
      if (ticket.ownsBusy()) this.busy.set(false);
    }
  }

  private async handleRedeemFailure(
    target: RedeemTarget,
    error: unknown,
    ticket: OperationTicket,
  ): Promise<void> {
    if (!ticket.current()) return;
    const fallbackError = errorMessage(error);
    const refreshed = await this.load();
    if (!ticket.current()) return;
    if (refreshed === null) {
      this.redeemErrorTone.set('danger');
      this.redeemError.set(fallbackError);
      return;
    }
    const latest = refreshed.find((voucher) => voucher.id === target.voucher.id);
    if (!latest) {
      this.redeemAttempt = null;
      this.redeeming.set(null);
      this.redeemError.set('');
      const warning = `O vale ${target.voucher.code} já não está disponível nesta vista. Verifique o histórico antes de repetir o resgate.`;
      this.warning.set(warning);
      this.toast.show(warning, { tone: 'warning' });
      return;
    }
    if (latest.remainingAmount !== target.voucher.remainingAmount) {
      this.handleBalanceChanged(target, latest);
      return;
    }
    if (!this.canRedeem(latest)) {
      this.redeemAttempt = null;
      this.redeeming.set(null);
      this.redeemError.set('');
      this.warning.set(fallbackError);
      this.toast.show(fallbackError, { tone: 'warning' });
      return;
    }
    this.redeemErrorTone.set('danger');
    this.redeemError.set(fallbackError);
    this.redeeming.set({ ...target, voucher: latest });
  }

  private handleBalanceChanged(target: RedeemTarget, latest: GiftVoucher): void {
    const warning =
      `O saldo do vale ${latest.code} já foi alterado ` +
      `(de ${euros(target.voucher.remainingAmount)} para ${euros(latest.remainingAmount)}). ` +
      'Verifique o histórico antes de tentar novamente.';
    this.redeemAttempt = null;
    if (this.canRedeem(latest)) {
      this.redeemErrorTone.set('warning');
      this.redeemError.set(warning);
      this.redeeming.set({ ...target, voucher: latest, amount: '' });
      return;
    }
    this.redeeming.set(null);
    this.redeemError.set('');
    this.warning.set(warning);
    this.toast.show(warning, { tone: 'warning' });
  }

  protected openVoid(voucher: GiftVoucher): void {
    this.voidError.set('');
    this.notice.set('');
    this.warning.set('');
    this.voiding.set({ voucher, reason: '' });
  }

  protected updateVoidReason(value: unknown): void {
    const text = value === null || value === undefined ? '' : String(value);
    this.voiding.update((target) => (target ? { ...target, reason: text } : target));
  }

  protected requestCloseVoid(): void {
    if (this.busy()) return;
    this.voiding.set(null);
    this.voidError.set('');
  }

  protected async confirmVoid(): Promise<void> {
    const target = this.voiding();
    if (!target || this.busy()) return;
    const reason = target.reason.trim();
    if (reason.length < 3 || reason.length > MAX_VOID_REASON_LENGTH) {
      this.voidError.set('Indique um motivo entre 3 e 300 caracteres.');
      return;
    }
    this.busy.set(true);
    this.voidError.set('');
    const ticket = this.mutationOp.begin();
    try {
      await firstValueFrom(
        this.api.voidVoucher(target.voucher.id, {
          reason,
          version: target.voucher.version,
        }),
      );
      if (!ticket.current()) return;
      this.voiding.set(null);
      this.notice.set(`Vale ${target.voucher.code} anulado.`);
      this.toast.show(`Vale ${target.voucher.code} anulado.`, { tone: 'success' });
      await this.load();
    } catch (error) {
      if (!ticket.current()) return;
      this.voidError.set(errorMessage(error));
      const refreshed = await this.load();
      if (!ticket.current() || refreshed === null) return;
      const latest = refreshed.find((voucher) => voucher.id === target.voucher.id);
      if (latest) this.voiding.set({ ...target, voucher: latest });
      else this.voiding.set(null);
    } finally {
      if (ticket.ownsBusy()) this.busy.set(false);
    }
  }

  protected closePrint(): void {
    this.printing.set(null);
    this.releasePrintIsolation();
  }

  protected printTicket(): void {
    const win = this.document.defaultView;
    if (!win || typeof win.print !== 'function') return;
    this.preparePrintTicket();
    win.print();
  }

  private preparePrintTicket(): void {
    const ticket = this.voucherTicket()?.nativeElement;
    if (!ticket) return;
    this.removePrintRoot();
    const root = this.document.createElement('div');
    root.className = 'gf-print-root';
    root.appendChild(ticket.cloneNode(true));
    this.document.body.appendChild(root);
    this.document.documentElement.classList.add(PRINT_ISOLATION_CLASS);
  }

  private releasePrintIsolation(): void {
    this.removePrintRoot();
    this.document.documentElement.classList.remove(PRINT_ISOLATION_CLASS);
  }

  private removePrintRoot(): void {
    this.document.querySelectorAll('.gf-print-root').forEach((node) => node.remove());
  }
}
