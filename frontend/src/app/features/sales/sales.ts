import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  OnInit,
  inject,
  signal,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Session } from '../../core/auth';
import type { PosDraft } from '../../core/pos-draft.guard';
import { ReloadProtection } from '../../core/app-update';
import { euros, countLabel } from '../../core/format';
import {
  Article,
  ArticleKind,
  PAYMENT_METHOD_LABELS,
  PAYMENT_METHOD_OPTIONS,
  Patient,
  Sale,
} from '../../core/models';
import { Dialog } from '../../shared/dialog';
import { Icon } from '../../shared/icon';
import { LoadError } from '../../shared/load-error';
import { Pagination } from '../../shared/pagination';
import { ThermalTicket } from '../../domain/thermal-ticket';
import { PageHeader } from '../../shared/ui/page-header';
import {
  UiAlert,
  UiBadge,
  UiButton,
  UiCard,
  UiEmptyState,
  UiField,
  UiSkeleton,
} from '../../shared/ui/primitives';
import { ToastService } from '../../shared/ui/toast';
import { saleTicketDate } from './sales-history';
import { ChipsScrollCue } from './chips-scroll-cue';
import { CartLine } from './sales-catalog';
import { SalesCatalogStore } from './sales-catalog.store';
import { SalesPatientsStore } from './sales-patients.store';
import { SalesStore } from './sales.store';

@Component({
  selector: 'gf-sales',
  providers: [SalesStore, SalesCatalogStore, SalesPatientsStore],
  imports: [
    UiCard,
    FormsModule,
    RouterLink,
    Dialog,
    Icon,
    LoadError,
    PageHeader,
    Pagination,
    ThermalTicket,
    UiAlert,
    UiBadge,
    UiButton,
    UiEmptyState,
    UiField,
    UiSkeleton,
    ChipsScrollCue,
  ],
  templateUrl: './sales.html',
  styleUrl: './sales.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Sales implements OnInit, PosDraft {
  protected readonly countLabel = countLabel;
  protected readonly euros = euros;
  protected readonly methods = PAYMENT_METHOD_OPTIONS;
  protected readonly methodLabels = PAYMENT_METHOD_LABELS;
  protected readonly skeletonTiles = [1, 2, 3, 4, 5, 6];

  private readonly reloadProtection = inject(ReloadProtection);
  private readonly toast = inject(ToastService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly session = inject(Session);
  private readonly sales = inject(SalesStore);

  // Store state projections for template bindings
  protected readonly loading = this.sales.loading;
  protected readonly busy = this.sales.busy;
  protected readonly error = this.sales.error;
  protected readonly paymentError = this.sales.paymentError;
  protected readonly families = this.sales.families;
  protected readonly articles = this.sales.articles;
  protected readonly search = this.sales.search;
  protected readonly selectedFamilyId = this.sales.selectedFamilyId;
  protected readonly selectedKind = this.sales.selectedKind;
  protected readonly noFamilyId = this.sales.noFamilyId;
  protected readonly cart = this.sales.cart;
  protected readonly patient = this.sales.patient;
  protected readonly choosingPatient = this.sales.choosingPatient;
  protected readonly confirmPatientDiscard = this.sales.confirmPatientDiscard;
  protected readonly searchingPatients = this.sales.searchingPatients;
  protected readonly patientResults = this.sales.patientResults;
  protected readonly patientQuery = this.sales.patientQuery;
  protected readonly patientError = this.sales.patientError;
  protected readonly creatingPatient = this.sales.creatingPatient;
  protected readonly newPatient = this.sales.newPatient;
  protected readonly paying = this.sales.paying;
  protected readonly method = this.sales.method;
  protected readonly ticket = this.sales.ticket;
  protected readonly cashClosedToday = this.sales.cashClosedToday;
  protected readonly openingReadFailed = this.sales.openingReadFailed;
  protected readonly openingLoading = this.sales.openingLoading;
  protected readonly pending = this.sales.pending;
  protected readonly recoveryUnreadable = this.sales.recoveryUnreadable;
  protected readonly unreadableRecoveryKey = this.sales.unreadableRecoveryKey;
  protected readonly recoveryNote = this.sales.recoveryNote;
  protected readonly recoveryMismatch = this.sales.recoveryMismatch;
  protected readonly recoveryRejectedNotFound = this.sales.recoveryRejectedNotFound;
  protected readonly confirmingDiscardMismatch = this.sales.confirmingDiscardMismatch;
  protected readonly preselectNotice = this.sales.preselectNotice;
  protected readonly recoveryAction = this.sales.recoveryAction;
  protected readonly packTemplates = this.sales.packTemplates;
  protected readonly packTemplatesLoading = this.sales.packTemplatesLoading;
  protected readonly packTemplatesFailed = this.sales.packTemplatesFailed;
  protected readonly frozen = this.sales.frozen;
  protected readonly total = this.sales.total;
  protected readonly totalItems = this.sales.totalItems;
  protected readonly hasActiveFilters = this.sales.hasActiveFilters;
  protected readonly isAdmin = this.sales.isAdmin;
  protected readonly needsPatientForPack = this.sales.needsPatientForPack;
  protected readonly invalidNewPatientPhone = this.sales.invalidNewPatientPhone;
  protected readonly rootFamilies = this.sales.rootFamilies;
  protected readonly hasUnassignedArticles = this.sales.hasUnassignedArticles;
  protected readonly showFamilyChips = this.sales.showFamilyChips;
  protected readonly hasMultipleKinds = this.sales.hasMultipleKinds;
  protected readonly selectedRootFamilyId = this.sales.selectedRootFamilyId;
  protected readonly subfamilyFilter = this.sales.subfamilyFilter;
  protected readonly filteredArticles = this.sales.filteredArticles;
  protected readonly tiles = this.sales.tiles;
  protected readonly pageSize = this.sales.pageSize;
  protected readonly tileCount = this.sales.tileCount;
  protected readonly page = this.sales.page;
  protected readonly pageTiles = this.sales.pageTiles;

  // Component-owned route-leave & establishment-switch guard state
  protected readonly confirmDeparture = signal(false);
  protected readonly establishmentChanging = signal(false);
  private switchFromClinic: string | null | undefined;
  private departure: Promise<boolean> | null = null;
  private resolveDeparture?: (leave: boolean) => void;

  ngOnInit(): void {
    // A basket is a draft even when it contains no editable form fields.
    this.reloadProtection.register(
      () => this.busy() || this.cart().length > 0 || this.frozen(),
      this.destroyRef,
    );
    this.destroyRef.onDestroy(() => {
      this.decideDeparture(true);
    });
    this.sales.restoreAttempt();
    this.route.queryParamMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((params) => {
      const clientId = params.get('cliente')?.trim() ?? '';
      if (!clientId) return;
      // Strip the patient ID immediately so it does not remain in the URL or browser history.
      void this.router.navigate([], {
        relativeTo: this.route,
        queryParams: { cliente: null },
        queryParamsHandling: 'merge',
        replaceUrl: true,
      });
      void this.sales.preselectPatientById(clientId);
    });
    void this.sales.load();
  }

  confirmLeaving(): boolean | Promise<boolean> {
    if (this.establishmentChanging())
      return this.switchFromClinic !== this.sales.context()?.clinicId;
    if (this.busy()) {
      if (this.recoveryAction() === 'retrying') {
        this.toast.show('Aguarde o fim da cobrança', { duration: 4000 });
      }
      return false;
    }
    if (!this.cart().length || this.frozen()) return true;
    this.departure ??= new Promise((resolve) => (this.resolveDeparture = resolve));
    this.confirmDeparture.set(true);
    return this.departure;
  }

  async confirmEstablishmentSwitch(change: () => Promise<void>): Promise<boolean> {
    if (!(await this.confirmLeaving()) || this.sales.isDestroyed) return false;
    this.switchFromClinic = this.sales.context()?.clinicId;
    this.establishmentChanging.set(true);
    try {
      await change();
      return true;
    } finally {
      this.establishmentChanging.set(false);
    }
  }

  protected decideDeparture(leave: boolean): void {
    this.resolveDeparture?.(leave);
    this.resolveDeparture = undefined;
    this.departure = null;
    this.confirmDeparture.set(false);
  }

  protected packSessions(articleId: string): number | null {
    return this.sales.packSessions(articleId);
  }

  protected goToPage(page: number): void {
    this.sales.goToPage(page);
  }

  protected changeSearch(text: string): void {
    this.sales.changeSearch(text);
  }

  protected load(): Promise<void> {
    return this.sales.load();
  }

  protected loadOpening(force = false): Promise<void> {
    return this.sales.loadOpening(force);
  }

  protected selectFamily(familyId: string | null): void {
    const next = this.sales.selectFamily(familyId);
    // When selecting an intermediate family (A -> B -> C), the clicked chip is replaced by
    // "Tudo em B"; move focus there so keyboard users do not lose focus on DOM replacement.
    if (next && this.subfamilyFilter()?.parent.id === next) {
      setTimeout(() => {
        const target = document.querySelector<HTMLButtonElement>(`[data-subfamily-all="${next}"]`);
        target?.focus();
      });
    }
  }

  protected selectKind(kind: 'all' | ArticleKind): void {
    this.sales.selectKind(kind);
  }

  protected clearSearch(): void {
    this.sales.changeSearch('');
    setTimeout(() => document.getElementById('pos-search-input')?.focus());
  }

  protected clearFilters(): void {
    this.sales.clearFilters();
    setTimeout(() => document.getElementById('pos-search-input')?.focus());
  }

  protected cartQuantity(articleId: string): number {
    return this.sales.cartQuantity(articleId);
  }

  protected clearCart(): void {
    this.sales.clearCart();
  }

  protected scrollToBasket(): void {
    const basket = document.getElementById('pos-basket');
    basket?.scrollIntoView({ behavior: 'smooth', block: 'start' });
    basket?.focus({ preventScroll: true });
  }

  protected familyName(familyId?: string | null): string | null {
    return this.sales.familyName(familyId);
  }

  protected add(article: Article): void {
    this.sales.add(article);
  }

  protected setQuantity(line: CartLine, quantity: number): void {
    this.sales.setQuantity(line, quantity);
  }

  protected searchPatients(query: string): void {
    this.sales.searchPatients(query);
  }

  protected chooseSearchResult(patient: Patient): void {
    this.sales.chooseSearchResult(patient);
  }

  protected backToPatientSearch(): void {
    this.sales.backToPatientSearch();
  }

  protected startNewPatient(): void {
    this.sales.startNewPatient();
  }

  protected changeNewPatient(field: 'name' | 'phone' | 'taxNumber', value: string): void {
    this.sales.changeNewPatient(field, value);
  }

  protected createPatient(): Promise<void> {
    return this.sales.createPatient();
  }

  protected openPatientDialog(): void {
    this.sales.openPatientDialog();
  }

  protected hasPatientDialogDraft(): boolean {
    return this.sales.hasPatientDialogDraft();
  }

  protected requestClosePatientDialog(): void {
    this.sales.requestClosePatientDialog();
  }

  protected discardPatientDialog(): void {
    this.sales.discardPatientDialog();
  }

  protected closePatientDialog(): void {
    this.sales.closePatientDialog();
  }

  protected choosePatient(patient: Patient | null): void {
    this.sales.choosePatient(patient);
  }

  protected ticketDate(sale: Sale): string {
    return saleTicketDate(sale.createdAt, this.session.timeZone());
  }

  protected openPayment(): void {
    this.sales.openPayment();
  }

  protected finish(): Promise<void> {
    return this.sales.finish();
  }

  protected recover(): Promise<void> {
    return this.sales.recover();
  }

  protected requestDiscardMismatch(): void {
    this.sales.requestDiscardMismatch();
  }

  protected cancelDiscardMismatch(): void {
    this.sales.cancelDiscardMismatch();
  }

  protected discardMismatchedAttempt(): void {
    this.sales.discardMismatchedAttempt();
  }
}
