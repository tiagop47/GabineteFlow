import { DestroyRef, Injectable, computed, inject, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { EMPTY, Subject, catchError, firstValueFrom, switchMap, timer } from 'rxjs';
import { Session } from '../../core/auth';
import { CashState } from '../../core/cash-state';
import { ClinicApi } from '../../core/clinic-api';
import { errorMessage } from '../../core/errors';
import {
  DEFAULT_COUNTRY_CODE,
  formatInternationalPhone,
  isValidNationalPhone,
  splitPhone,
} from '../../core/phone';
import {
  Article,
  ArticleFamily,
  ArticleKind,
  CreateSale,
  Patient,
  PaymentMethod,
  Sale,
} from '../../core/models';
import { compactScreen } from '../../shared/paged';
import { SaleAttempt, SaleRecoveryStore } from './sale-recovery';
import { SessionPackTemplate, SessionPacksApi } from './session-packs-api';
import {
  CartLine,
  NO_FAMILY_ID,
  buildChildrenByParent,
  buildDescendantsByFamily,
  buildFamiliesWithStock,
  buildSelectedFamilyBranch,
  filterSalesArticles,
  hasMultipleArticleKinds,
  resolveSubfamilyFilter,
} from './sales-catalog';

export type RecoveryContext = { userId: string; clinicId: string };

const MAX_QUANTITY = 999;
// Few enough on a phone to stay within a screen or two, above the basket.
const TILES_PER_PAGE_COMPACT = 8;
const TILES_PER_PAGE_WIDE = 24;

/**
 * Local feature store for the POS / Sales screen (scoped to the Sales component).
 * Owns catalog loading, cart mutations, patient search/creation, and crash-safe payment recovery.
 */
@Injectable()
export class SalesStore {
  private readonly api = inject(ClinicApi);
  private readonly cashState = inject(CashState);
  private readonly packs = inject(SessionPacksApi);
  private readonly recoveryStore = inject(SaleRecoveryStore);
  private readonly session = inject(Session);
  private readonly destroyRef = inject(DestroyRef);

  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly paymentError = signal('');
  readonly families = signal<ArticleFamily[]>([]);
  readonly articles = signal<Article[]>([]);
  readonly search = signal('');
  // null shows everything; the noFamilyId sentinel groups articles without a family.
  readonly selectedFamilyId = signal<string | null>(null);
  readonly selectedKind = signal<'all' | ArticleKind>('all');
  readonly noFamilyId = NO_FAMILY_ID;
  readonly cart = signal<CartLine[]>([]);
  readonly patient = signal<Patient | null>(null);
  readonly choosingPatient = signal(false);
  readonly confirmPatientDiscard = signal(false);
  private readonly patientSearch = new Subject<string>();
  readonly searchingPatients = signal(false);
  readonly patientResults = signal<Patient[]>([]);
  readonly patientQuery = signal('');
  readonly patientError = signal('');
  readonly creatingPatient = signal(false);
  readonly newPatient = signal({ name: '', phone: '', taxNumber: '' });
  readonly paying = signal(false);
  readonly method = signal<PaymentMethod>('Cash');
  readonly ticket = signal<Sale | null>(null);
  readonly cashClosedToday = this.cashState.cashClosedToday;
  readonly openingReadFailed = this.cashState.openingReadFailed;
  readonly openingLoading = this.cashState.openingLoading;
  // Intenção congelada enquanto o resultado do registo ficar por confirmar.
  readonly pending = signal<SaleAttempt | null>(null);
  private recoveryContext: RecoveryContext | null = null;
  private initialConflictRejected = false;
  readonly recoveryUnreadable = signal(false);
  readonly unreadableRecoveryKey = signal<string | null>(null);
  readonly recoveryNote = signal('');
  readonly recoveryMismatch = signal<Sale | null>(null);
  readonly recoveryRejectedNotFound = signal(false);
  readonly confirmingDiscardMismatch = signal(false);
  readonly preselectNotice = signal('');
  readonly recoveryAction = signal<'verifying' | 'retrying' | null>(null);
  readonly packTemplates = signal<SessionPackTemplate[]>([]);
  readonly packTemplatesLoading = signal(true);
  readonly packTemplatesFailed = signal(false);

  private readonly compact = compactScreen();
  private readonly requestedPage = signal(1);
  private preselectRequestId = 0;
  private loadVersion = 0;
  private destroyed = false;
  // Kept until the sale is confirmed, so a retry after a lost response cannot charge twice.
  private saleKey = crypto.randomUUID();

  readonly frozen = computed(() => this.pending() !== null || this.recoveryUnreadable());

  readonly total = computed(() =>
    this.cart().reduce((sum, line) => sum + line.article.price * line.quantity, 0),
  );
  readonly totalItems = computed(() => this.cart().reduce((sum, line) => sum + line.quantity, 0));
  private readonly cartQuantityByArticle = computed(() => {
    const map = new Map<string, number>();
    for (const line of this.cart()) {
      map.set(line.article.id, line.quantity);
    }
    return map;
  });
  readonly hasActiveFilters = computed(
    () => this.selectedKind() !== 'all' || this.selectedFamilyId() !== null,
  );
  readonly isAdmin = computed(() => this.session.can('Clinical.Manage'));

  // Only active templates turn an article into a pack; a failed read never blocks the POS.
  private readonly packSessionsByArticle = computed(() => {
    const sessions = new Map<string, number>();
    for (const template of this.packTemplates()) {
      if (template.active) sessions.set(template.articleId, template.sessionCount);
    }
    return sessions;
  });

  // Without the template list we cannot rule a pack out, so a new sale fails closed.
  readonly needsPatientForPack = computed(() => {
    if (this.patient() || this.pending() || !this.cart().length) return false;
    if (this.packTemplatesFailed()) return true;
    return this.cart().some((line) => this.packSessionsByArticle().has(line.article.id));
  });

  readonly invalidNewPatientPhone = computed(() => {
    const phone = this.newPatient().phone.trim();
    if (!phone) return false;
    const { code, number } = splitPhone(formatInternationalPhone(DEFAULT_COUNTRY_CODE, phone));
    return !isValidNationalPhone(code, number);
  });

  private readonly familyById = computed(
    () => new Map(this.families().map((family) => [family.id, family])),
  );

  private readonly familiesWithStock = computed(() =>
    buildFamiliesWithStock(this.articles(), this.familyById()),
  );

  private readonly childrenByParent = computed(() =>
    buildChildrenByParent(this.families(), this.familiesWithStock()),
  );

  private readonly descendantsByFamily = computed(() =>
    buildDescendantsByFamily(this.families(), this.familiesWithStock(), this.childrenByParent()),
  );

  readonly rootFamilies = computed(() => this.childrenByParent().get(null) ?? []);

  readonly hasUnassignedArticles = computed(() =>
    this.articles().some((article) => !article.familyId),
  );

  readonly showFamilyChips = computed(() => this.rootFamilies().length > 0);

  readonly hasMultipleKinds = computed(() => hasMultipleArticleKinds(this.articles()));

  private readonly selectedFamilyBranch = computed(() =>
    buildSelectedFamilyBranch(this.selectedFamilyId(), this.familyById()),
  );

  readonly selectedRootFamilyId = computed(() => this.selectedFamilyBranch()[0]?.id ?? null);

  readonly subfamilyFilter = computed(() =>
    resolveSubfamilyFilter(this.selectedFamilyBranch(), this.childrenByParent()),
  );

  readonly filteredArticles = computed(() =>
    filterSalesArticles(
      this.articles(),
      this.search(),
      this.selectedKind(),
      this.selectedFamilyId(),
      this.descendantsByFamily(),
    ),
  );

  readonly tiles = computed(() => ({
    articles: this.filteredArticles(),
  }));

  readonly pageSize = computed(() =>
    this.compact() ? TILES_PER_PAGE_COMPACT : TILES_PER_PAGE_WIDE,
  );
  readonly tileCount = computed(() => this.filteredArticles().length);
  // Clamped: resizing the window or a smaller catalog must never leave an empty page.
  readonly page = computed(() =>
    Math.min(this.requestedPage(), Math.max(1, Math.ceil(this.tileCount() / this.pageSize()))),
  );
  readonly pageTiles = computed(() => {
    const articles = this.filteredArticles();
    const start = (this.page() - 1) * this.pageSize();
    return {
      articles: articles.slice(start, start + this.pageSize()),
    };
  });

  constructor() {
    this.destroyRef.onDestroy(() => {
      this.destroyed = true;
    });
    this.patientSearch
      .pipe(
        switchMap((query) =>
          query.length < 2
            ? EMPTY
            : timer(250).pipe(
                switchMap(() => this.api.patients(query)),
                catchError((error) => {
                  this.patientError.set(errorMessage(error));
                  this.searchingPatients.set(false);
                  return EMPTY;
                }),
              ),
        ),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe((found) => {
        this.patientResults.set(found.filter((patient) => patient.active));
        this.searchingPatients.set(false);
      });
  }

  get isDestroyed(): boolean {
    return this.destroyed;
  }

  context(): RecoveryContext | null {
    const user = this.session.user();
    const clinicId = this.session.establishmentId() ?? user?.clinicId ?? null;
    return user?.id && clinicId ? { userId: user.id, clinicId } : null;
  }

  packSessions(articleId: string): number | null {
    return this.packSessionsByArticle().get(articleId) ?? null;
  }

  cartQuantity(articleId: string): number {
    return this.cartQuantityByArticle().get(articleId) ?? 0;
  }

  familyName(familyId?: string | null): string | null {
    if (!familyId) return null;
    return this.familyById().get(familyId)?.name ?? null;
  }

  goToPage(page: number): void {
    this.requestedPage.set(page);
  }

  changeSearch(text: string): void {
    this.search.set(text);
    this.requestedPage.set(1);
  }

  selectFamily(familyId: string | null): string | null {
    const next = familyId !== null && this.selectedFamilyId() === familyId ? null : familyId;
    this.selectedFamilyId.set(next);
    this.requestedPage.set(1);
    return next;
  }

  selectKind(kind: 'all' | ArticleKind): void {
    this.selectedKind.set(kind);
    this.requestedPage.set(1);
  }

  clearFilters(): void {
    this.selectedKind.set('all');
    this.selectedFamilyId.set(null);
    this.requestedPage.set(1);
  }

  clearCart(): void {
    if (this.frozen()) return;
    this.changeBasket(() => []);
  }

  add(article: Article): void {
    if (this.frozen()) return;
    this.changeBasket((cart) => {
      const line = cart.find((x) => x.article.id === article.id);
      return line
        ? cart.map((x) =>
            x === line ? { ...x, quantity: Math.min(x.quantity + 1, MAX_QUANTITY) } : x,
          )
        : [...cart, { article, quantity: 1 }];
    });
  }

  setQuantity(line: CartLine, quantity: number): void {
    if (this.frozen()) return;
    const next = Math.min(Math.trunc(quantity), MAX_QUANTITY);
    this.changeBasket((cart) =>
      next >= 1
        ? cart.map((x) => (x === line ? { ...x, quantity: next } : x))
        : cart.filter((x) => x !== line),
    );
  }

  async load(): Promise<void> {
    const version = ++this.loadVersion;
    this.loading.set(true);
    this.packTemplatesLoading.set(true);
    void this.loadOpening();
    try {
      // A failed read never blocks the POS, but it is tracked: an unknown catalog cannot
      // prove that an article is not a pack, so sales then require a patient.
      const templatesRequest = firstValueFrom(this.packs.templates())
        .then(
          (templates) => {
            if (this.destroyed || version !== this.loadVersion) return;
            this.packTemplatesFailed.set(false);
            this.packTemplates.set(templates);
          },
          () => {
            if (this.destroyed || version !== this.loadVersion) return;
            this.packTemplatesFailed.set(true);
            this.packTemplates.set([]);
          },
        )
        .finally(() => {
          if (!this.destroyed && version === this.loadVersion) {
            this.packTemplatesLoading.set(false);
          }
        });
      const [families, articles] = await Promise.all([
        firstValueFrom(this.api.articleFamilies()),
        firstValueFrom(this.api.articles()),
        templatesRequest,
      ]);
      if (this.destroyed || version !== this.loadVersion) return;
      this.error.set('');
      this.families.set(families);
      this.articles.set(articles.filter((x) => x.sellable));
      const attempt = this.pending();
      if (attempt) this.restoreBasket(attempt);
    } catch (error) {
      if (this.destroyed || version !== this.loadVersion) return;
      this.error.set(errorMessage(error));
    } finally {
      if (!this.destroyed && version === this.loadVersion) {
        this.loading.set(false);
      }
    }
  }

  async loadOpening(force = false): Promise<void> {
    await this.cashState.loadOpening({ force });
  }

  searchPatients(query: string): void {
    this.patientQuery.set(query);
    this.patientResults.set([]);
    this.patientError.set('');
    this.searchingPatients.set(query.trim().length >= 2);
    this.patientSearch.next(query.trim());
  }

  chooseSearchResult(patient: Patient): void {
    if (this.choosingPatient() && this.patientResults().includes(patient)) {
      this.choosePatient(patient);
    }
  }

  backToPatientSearch(): void {
    this.creatingPatient.set(false);
    this.searchPatients(this.patientQuery());
  }

  startNewPatient(): void {
    const typed = this.patientQuery().trim();
    this.newPatient.set({ name: /\p{L}/u.test(typed) ? typed : '', phone: '', taxNumber: '' });
    this.searchPatients('');
    this.patientQuery.set(typed);
    this.creatingPatient.set(true);
  }

  changeNewPatient(field: 'name' | 'phone' | 'taxNumber', value: string): void {
    this.newPatient.update((current) => ({ ...current, [field]: value }));
  }

  async createPatient(): Promise<void> {
    const { name, phone, taxNumber } = this.newPatient();
    if (this.busy() || !name.trim()) return;
    this.busy.set(true);
    this.patientError.set('');
    try {
      this.choosePatient(
        await firstValueFrom(
          this.api.createPatient({
            name: name.trim(),
            email: null,
            phone: formatInternationalPhone(DEFAULT_COUNTRY_CODE, phone),
            taxNumber: taxNumber.trim() || null,
            birthDate: null,
          }),
        ),
      );
    } catch (error) {
      this.patientError.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  openPatientDialog(): void {
    if (this.frozen() || this.busy()) return;
    this.patientError.set('');
    this.confirmPatientDiscard.set(false);
    this.choosingPatient.set(true);
  }

  hasPatientDialogDraft(): boolean {
    return this.creatingPatient()
      ? Object.values(this.newPatient()).some((value) => value.trim().length > 0)
      : false;
  }

  requestClosePatientDialog(): void {
    if (this.busy()) return;
    if (this.hasPatientDialogDraft()) {
      this.confirmPatientDiscard.set(true);
      return;
    }
    this.closePatientDialog();
  }

  discardPatientDialog(): void {
    this.confirmPatientDiscard.set(false);
    this.closePatientDialog();
  }

  closePatientDialog(): void {
    if (this.busy()) return;
    this.resetPatientDialog();
  }

  choosePatient(patient: Patient | null): void {
    if (this.frozen()) return;
    this.preselectRequestId++;
    this.preselectNotice.set('');
    this.patient.set(patient);
    this.resetPatientDialog();
    this.saleKey = crypto.randomUUID();
  }

  openPayment(): void {
    this.paymentError.set('');
    if (this.needsPatientForPack()) {
      this.openPatientDialog();
      return;
    }
    this.paying.set(true);
  }

  async finish(): Promise<void> {
    if (this.busy() || this.packTemplatesLoading() || this.recoveryUnreadable()) return;
    const context = this.context();
    if (!context) {
      this.paymentError.set('Não foi possível identificar o gabinete. Atualize a página.');
      return;
    }
    const stored = this.pending();
    if (stored && !this.isCurrentRecoveryContext(context)) {
      this.paymentError.set('Volte ao gabinete da venda anterior para recuperar o registo.');
      return;
    }
    const attempt = stored ?? { key: this.saleKey, body: this.body() };
    const packError = this.missingPackPatientError(attempt, stored !== null);
    if (packError) {
      this.paymentError.set(packError);
      return;
    }
    if (!stored && !this.freezeNewAttempt(context, attempt)) return;
    await this.submitAttempt(attempt, stored !== null);
  }

  /** Reads the sale by its key instead of assuming that an unknown result means failure. */
  async recover(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.paymentError.set('');
    this.recoveryRejectedNotFound.set(false);
    this.recoveryAction.set('verifying');
    try {
      await this.verify(undefined, this.initialConflictRejected);
    } finally {
      if (!this.destroyed) {
        this.busy.set(false);
        this.recoveryAction.set(null);
      }
    }
  }

  requestDiscardMismatch(): void {
    if ((this.recoveryMismatch() || this.recoveryRejectedNotFound()) && this.pending())
      this.confirmingDiscardMismatch.set(true);
  }

  cancelDiscardMismatch(): void {
    this.confirmingDiscardMismatch.set(false);
  }

  discardMismatchedAttempt(): void {
    const pending = this.pending();
    if ((!this.recoveryMismatch() && !this.recoveryRejectedNotFound()) || !pending) return;
    this.clearAttempt(pending.key);
    this.saleKey = crypto.randomUUID();
    this.paymentError.set('');
    this.recoveryNote.set('');
    this.recoveryRejectedNotFound.set(false);
    this.initialConflictRejected = false;
    this.confirmingDiscardMismatch.set(false);
  }

  restoreAttempt(): void {
    const context = this.context();
    if (!context) return;
    this.recoveryRejectedNotFound.set(false);
    this.initialConflictRejected = false;
    try {
      const attempt = this.recoveryStore.read(context.userId, context.clinicId);
      if (attempt) {
        this.recoveryContext = context;
        this.pending.set(attempt);
      }
    } catch {
      // Fail closed: an unreadable intention must be resolved before a new sale.
      this.recoveryUnreadable.set(true);
      this.recoveryContext = context;
      try {
        this.unreadableRecoveryKey.set(
          this.recoveryStore.readKey(context.userId, context.clinicId),
        );
      } catch {
        // A missing key cannot be checked against the server.
      }
    }
  }

  async preselectPatientById(clientId: string): Promise<void> {
    if (this.hasOpenSaleOrRecovery(clientId)) {
      this.preselectNotice.set(this.ignoredPreselectMessage());
      return;
    }
    if (this.patient()?.id === clientId) return;
    const requestId = ++this.preselectRequestId;
    try {
      const loaded = await firstValueFrom(this.api.patient(clientId));
      if (this.destroyed || requestId !== this.preselectRequestId) return;
      if (this.hasOpenSaleOrRecovery(clientId)) {
        this.preselectNotice.set(this.ignoredPreselectMessage());
        return;
      }
      if (!loaded.active) {
        this.preselectNotice.set('O cliente indicado está inativo e não foi pré-selecionado.');
        return;
      }
      this.preselectNotice.set('');
      this.patient.set(loaded);
      this.saleKey = crypto.randomUUID();
    } catch {
      if (this.destroyed || requestId !== this.preselectRequestId) return;
      this.preselectNotice.set('Não foi possível pré-selecionar o cliente indicado.');
    }
  }

  private resetPatientDialog(): void {
    this.confirmPatientDiscard.set(false);
    this.choosingPatient.set(false);
    this.creatingPatient.set(false);
    this.searchPatients('');
  }

  private missingPackPatientError(attempt: SaleAttempt, fromRecovery: boolean): string | null {
    // Packs always need a patient: the backend rejects the sale without one. A frozen
    // intention keeps the body it was recorded with; a failed template read cannot rule
    // a pack out, so a new sale then requires a patient.
    if (attempt.body.patientId || !attempt.body.items.length) return null;
    const unknownTemplates = !fromRecovery && this.packTemplatesFailed();
    const hasPack = attempt.body.items.some((item) =>
      this.packSessionsByArticle().has(item.articleId),
    );
    if (!unknownTemplates && !hasPack) return null;
    return unknownTemplates
      ? 'Não foi possível verificar os packs de sessões. Selecione um cliente para continuar.'
      : 'Selecione um cliente para vender um pack de sessões.';
  }

  private freezeNewAttempt(context: RecoveryContext, attempt: SaleAttempt): boolean {
    if (!this.cart().length) return false;
    try {
      // Persist the intention before the request: a lost response must stay repeatable.
      this.recoveryStore.save(context.userId, context.clinicId, attempt);
    } catch {
      this.paymentError.set('Não foi possível guardar a venda para recuperação; nada foi enviado.');
      return false;
    }
    this.recoveryContext = context;
    this.pending.set(attempt);
    return true;
  }

  private async submitAttempt(attempt: SaleAttempt, fromRecovery: boolean): Promise<void> {
    this.busy.set(true);
    this.recoveryAction.set('retrying');
    this.paymentError.set('');
    this.recoveryRejectedNotFound.set(false);
    this.initialConflictRejected = false;
    try {
      const sale = await firstValueFrom(this.api.sell(attempt.body, attempt.key));
      this.confirm(sale, attempt.key);
    } catch (error) {
      await this.settle(error, fromRecovery);
    } finally {
      if (!this.destroyed) {
        this.busy.set(false);
        this.recoveryAction.set(null);
      }
    }
  }

  private isStaleRecoveryContext(): boolean {
    return !this.destroyed && !this.isCurrentRecoveryContext();
  }

  private async settle(error: unknown, retry: boolean): Promise<void> {
    if (this.isStaleRecoveryContext()) return;
    const isConflict = error instanceof HttpErrorResponse && error.status === 409;
    const cashDayClosed = isConflict && error.error?.code === 'SalesCashDayClosed';
    const rejected = definitelyRejected(error);
    if (!retry && (rejected || cashDayClosed)) {
      // A rejection can rule out this request only. A previous request may still commit.
      this.releasePendingAttempt();
      this.paymentError.set(errorMessage(error));
      return;
    }
    if (isConflict) {
      if (!retry) this.initialConflictRejected = true;
      const message = errorMessage(error);
      await this.verify(
        cashDayClosed ? message : `Não foi possível confirmar o registo da venda. ${message}`,
        !retry,
      );
      return;
    }
    if (retry && rejected) {
      // A rejection can rule out this request only. A previous request may still commit.
      this.recoveryRejectedNotFound.set(false);
      this.initialConflictRejected = false;
      this.recoveryNote.set('');
      this.paymentError.set(errorMessage(error));
      return;
    }
    this.paymentError.set(
      'Não foi possível confirmar o registo da venda. Verifique antes de repetir.',
    );
    await this.verify(undefined, false);
  }

  private releasePendingAttempt(): void {
    const attempt = this.pending();
    if (!attempt) return;
    this.clearAttempt(attempt.key);
    this.saleKey = crypto.randomUUID();
  }

  private async verify(conflictMessage?: string, rejectedByServer = false): Promise<void> {
    const pending = this.pending();
    const key = pending?.key ?? this.unreadableRecoveryKey();
    if (!key) return;
    if (!this.isCurrentRecoveryContext()) {
      this.recoveryNote.set('Volte ao gabinete da venda anterior para recuperar o registo.');
      return;
    }
    try {
      const sale = await firstValueFrom(this.api.saleByKey(key));
      if (this.isStaleRecoveryContext()) return;
      this.handleVerifiedSale(sale, pending, key);
    } catch (error) {
      if (this.isStaleRecoveryContext()) return;
      this.handleVerifyFailure(error, conflictMessage, rejectedByServer);
    }
  }

  private handleVerifiedSale(sale: Sale, pending: SaleAttempt | null, key: string): void {
    this.recoveryRejectedNotFound.set(false);
    // A readable attempt must match the recorded sale before it can be confirmed;
    // a mismatch stays frozen so the operator can check the real sale first.
    if (pending && !this.saleMatchesAttempt(sale, pending)) {
      this.recoveryMismatch.set(sale);
      this.paymentError.set(
        'A venda encontrada para a chave pendente não corresponde ao cesto guardado; nada foi confirmado.',
      );
      this.recoveryNote.set(
        'O registo da venda encontrado difere do cesto deste dispositivo (cliente, pagamento ou artigos). Verifique a venda anterior antes de tentar novamente.',
      );
      return;
    }
    this.confirm(sale, key);
  }

  private handleVerifyFailure(
    error: unknown,
    conflictMessage: string | undefined,
    rejectedByServer: boolean,
  ): void {
    if (conflictMessage) this.paymentError.set(conflictMessage);
    // A definite server rejection plus a 404 lookup means nothing was written:
    // the frozen attempt can be discarded. Uncertain outcomes keep the safe flow.
    if (
      rejectedByServer &&
      !this.recoveryUnreadable() &&
      error instanceof HttpErrorResponse &&
      error.status === 404
    ) {
      this.recoveryRejectedNotFound.set(true);
    }
    this.showLookupResult(error);
  }

  private showLookupResult(error: unknown): void {
    this.recoveryNote.set(
      error instanceof HttpErrorResponse && error.status === 404
        ? this.recoveryUnreadable()
          ? 'A venda ainda não foi encontrada. Verifique novamente ou contacte o suporte com a referência.'
          : this.recoveryRejectedNotFound()
            ? 'A venda ainda não foi encontrada. Repita com a mesma chave. Como o servidor recusou o primeiro envio, também pode descartar a tentativa.'
            : 'A venda ainda não foi encontrada. Repita com a mesma chave.'
        : 'Não foi possível verificar a venda anterior. Tente verificar novamente.',
    );
  }

  /** The recorded sale must carry the same patient, method and per-article quantities as the frozen attempt. */
  private saleMatchesAttempt(sale: Sale, attempt: SaleAttempt): boolean {
    if (sale.method !== attempt.body.method) return false;
    if ((sale.patientId ?? null) !== (attempt.body.patientId ?? null)) return false;
    const expected = new Map<string, number>();
    for (const item of attempt.body.items) {
      expected.set(item.articleId, (expected.get(item.articleId) ?? 0) + item.quantity);
    }
    const actual = new Map<string, number>();
    for (const line of sale.lines) {
      actual.set(line.articleId, (actual.get(line.articleId) ?? 0) + line.quantity);
    }
    if (actual.size !== expected.size) return false;
    for (const [articleId, quantity] of expected) {
      if (actual.get(articleId) !== quantity) return false;
    }
    return true;
  }

  private confirm(sale: Sale, key: string): void {
    if (!this.destroyed && !this.isCurrentRecoveryContext()) return;
    this.clearAttempt(key);
    this.recoveryMismatch.set(null);
    this.recoveryRejectedNotFound.set(false);
    this.initialConflictRejected = false;
    this.confirmingDiscardMismatch.set(false);
    if (this.destroyed) return;
    this.ticket.set(sale);
    this.paying.set(false);
    this.paymentError.set('');
    this.recoveryNote.set('');
    this.preselectNotice.set('');
    this.cart.set([]);
    this.patient.set(null);
    this.saleKey = crypto.randomUUID();
  }

  private clearAttempt(key: string): void {
    const context = this.recoveryContext;
    if (context && key) {
      try {
        if (this.unreadableRecoveryKey() === key)
          this.recoveryStore.clearVerified(context.userId, context.clinicId, key);
        else this.recoveryStore.clear(context.userId, context.clinicId, key);
      } catch {
        /* Keep the marker: verifying it later resolves it without charging twice. */
      }
    }
    if (this.pending()?.key === key || this.unreadableRecoveryKey() === key) {
      this.pending.set(null);
      this.unreadableRecoveryKey.set(null);
      this.recoveryUnreadable.set(false);
      this.recoveryContext = null;
      this.recoveryMismatch.set(null);
      this.recoveryRejectedNotFound.set(false);
      this.initialConflictRejected = false;
      this.confirmingDiscardMismatch.set(false);
    }
  }

  private isCurrentRecoveryContext(context = this.context()): boolean {
    return (
      !!context &&
      this.recoveryContext?.userId === context.userId &&
      this.recoveryContext.clinicId === context.clinicId
    );
  }

  /** Shows again what was being sold; the request itself keeps the stored body. */
  private restoreBasket(attempt: SaleAttempt): void {
    const articles = new Map(this.articles().map((article) => [article.id, article]));
    const lines = attempt.body.items.flatMap((item) => {
      const article = articles.get(item.articleId);
      return article ? [{ article, quantity: item.quantity }] : [];
    });
    if (lines.length !== attempt.body.items.length) return;
    this.cart.set(lines);
    this.method.set(attempt.body.method);
  }

  private body(): CreateSale {
    return {
      method: this.method(),
      patientId: this.patient()?.id ?? null,
      items: this.cart().map((x) => ({ articleId: x.article.id, quantity: x.quantity })),
    };
  }

  private hasOpenSaleOrRecovery(incomingClientId: string): boolean {
    if (this.frozen()) return true;
    if (this.cart().length > 0) return true;
    const current = this.patient();
    return current !== null && current.id !== incomingClientId;
  }

  private ignoredPreselectMessage(): string {
    return this.frozen()
      ? 'Existe uma venda por recuperar; o cliente da ligação foi ignorado.'
      : 'Já existe uma venda em curso; o cliente atual foi mantido.';
  }

  private changeBasket(change: (cart: CartLine[]) => CartLine[]): void {
    this.preselectNotice.set('');
    this.cart.update(change);
    this.saleKey = crypto.randomUUID();
  }
}

/** A 4xx answer (other than 408/409/429) means the server wrote nothing; anything else may have been written. */
function definitelyRejected(error: unknown): boolean {
  return (
    error instanceof HttpErrorResponse &&
    error.status >= 400 &&
    error.status < 500 &&
    error.status !== 408 &&
    error.status !== 409 &&
    error.status !== 429
  );
}
