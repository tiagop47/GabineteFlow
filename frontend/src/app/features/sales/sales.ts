import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  OnInit,
  computed,
  inject,
  signal,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { EMPTY, Subject, catchError, firstValueFrom, switchMap, timer } from 'rxjs';
import { Session } from '../../core/auth';
import { CashState } from '../../core/cash-state';
import type { PosDraft } from '../../core/pos-draft.guard';
import { ReloadProtection } from '../../core/app-update';
import { ClinicApi } from '../../core/clinic-api';
import { euros, countLabel } from '../../core/format';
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
  PAYMENT_METHOD_OPTIONS,
  Patient,
  PaymentMethod,
  Sale,
} from '../../core/models';
import { Dialog } from '../../shared/dialog';
import { Icon } from '../../shared/icon';
import { LoadError } from '../../shared/load-error';
import { compactScreen } from '../../shared/paged';
import { Pagination } from '../../shared/pagination';
import { ThermalTicket } from '../../shared/thermal-ticket';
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
import { SaleAttempt, SaleRecoveryStore } from './sale-recovery';
import { ToastService } from '../../shared/ui/toast';
import { saleTicketDate } from './sales-history';
import { ChipsScrollCue } from './chips-scroll-cue';
import { SessionPackTemplate, SessionPacksApi } from './session-packs-api';

interface CartLine {
  article: Article;
  quantity: number;
}

type RecoveryContext = { userId: string; clinicId: string };

const MAX_QUANTITY = 999;
// Few enough on a phone to stay within a screen or two, above the basket.
const TILES_PER_PAGE_COMPACT = 8;
const TILES_PER_PAGE_WIDE = 24;
const plain = (text: string) => text.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();

@Component({
  selector: 'gf-sales',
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
  private readonly reloadProtection = inject(ReloadProtection);
  private readonly toast = inject(ToastService);
  private readonly api = inject(ClinicApi);
  private readonly cashState = inject(CashState);
  private readonly packs = inject(SessionPacksApi);
  private readonly store = inject(SaleRecoveryStore);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly session = inject(Session);

  protected readonly euros = euros;
  protected readonly methods = PAYMENT_METHOD_OPTIONS;
  protected readonly loading = signal(true);
  protected readonly skeletonTiles = [1, 2, 3, 4, 5, 6];
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly paymentError = signal('');
  protected readonly families = signal<ArticleFamily[]>([]);
  protected readonly articles = signal<Article[]>([]);
  protected readonly search = signal('');
  // null shows everything; the noFamilyId sentinel groups articles without a family.
  protected readonly selectedFamilyId = signal<string | null>(null);
  protected readonly selectedKind = signal<'all' | ArticleKind>('all');
  protected readonly noFamilyId = '__none__';
  protected readonly cart = signal<CartLine[]>([]);
  protected readonly patient = signal<Patient | null>(null);
  protected readonly choosingPatient = signal(false);
  protected readonly confirmPatientDiscard = signal(false);
  private readonly patientSearch = new Subject<string>();
  protected readonly searchingPatients = signal(false);
  protected readonly patientResults = signal<Patient[]>([]);
  protected readonly patientQuery = signal('');
  protected readonly patientError = signal('');
  protected readonly creatingPatient = signal(false);
  protected readonly newPatient = signal({ name: '', phone: '', taxNumber: '' });
  protected readonly paying = signal(false);
  protected readonly method = signal<PaymentMethod>('Cash');
  protected readonly ticket = signal<Sale | null>(null);
  protected readonly cashClosedToday = this.cashState.cashClosedToday;
  protected readonly openingReadFailed = this.cashState.openingReadFailed;
  protected readonly openingLoading = this.cashState.openingLoading;
  protected readonly confirmDeparture = signal(false);
  protected readonly establishmentChanging = signal(false);
  private switchFromClinic: string | null | undefined;
  private departure: Promise<boolean> | null = null;
  private resolveDeparture?: (leave: boolean) => void;
  // Intenção congelada enquanto o resultado do registo ficar por confirmar.
  protected readonly pending = signal<SaleAttempt | null>(null);
  private recoveryContext: RecoveryContext | null = null;
  protected readonly recoveryUnreadable = signal(false);
  protected readonly unreadableRecoveryKey = signal<string | null>(null);
  protected readonly recoveryNote = signal('');
  protected readonly preselectNotice = signal('');
  protected readonly recoveryAction = signal<'verifying' | 'retrying' | null>(null);
  protected readonly packTemplates = signal<SessionPackTemplate[]>([]);
  protected readonly packTemplatesLoading = signal(true);
  protected readonly packTemplatesFailed = signal(false);
  private readonly compact = compactScreen();
  private readonly requestedPage = signal(1);
  private preselectRequestId = 0;
  private loadVersion = 0;
  private destroyed = false;

  // Kept until the sale is confirmed, so a retry after a lost response cannot charge twice.
  private saleKey = crypto.randomUUID();

  protected readonly frozen = computed(() => this.pending() !== null || this.recoveryUnreadable());

  protected readonly total = computed(() =>
    this.cart().reduce((sum, line) => sum + line.article.price * line.quantity, 0),
  );
  protected readonly totalItems = computed(() =>
    this.cart().reduce((sum, line) => sum + line.quantity, 0),
  );
  private readonly cartQuantityByArticle = computed(() => {
    const map = new Map<string, number>();
    for (const line of this.cart()) {
      map.set(line.article.id, line.quantity);
    }
    return map;
  });
  protected readonly hasActiveFilters = computed(
    () => this.selectedKind() !== 'all' || this.selectedFamilyId() !== null,
  );
  protected readonly isAdmin = computed(() => this.session.can('Clinical.Manage'));

  // Only active templates turn an article into a pack; a failed read never blocks the POS.
  private readonly packSessionsByArticle = computed(() => {
    const sessions = new Map<string, number>();
    for (const template of this.packTemplates()) {
      if (template.active) sessions.set(template.articleId, template.sessionCount);
    }
    return sessions;
  });

  protected packSessions(articleId: string): number | null {
    return this.packSessionsByArticle().get(articleId) ?? null;
  }

  // Without the template list we cannot rule a pack out, so a new sale fails closed.
  protected readonly needsPatientForPack = computed(() => {
    if (this.patient() || this.pending() || !this.cart().length) return false;
    if (this.packTemplatesFailed()) return true;
    return this.cart().some((line) => this.packSessionsByArticle().has(line.article.id));
  });

  private readonly familyById = computed(
    () => new Map(this.families().map((family) => [family.id, family])),
  );

  private readonly familiesWithStock = computed(() => {
    const byId = this.familyById();
    const shown = new Set<string>();
    for (const article of this.articles()) {
      let current = article.familyId ?? null;
      const visited = new Set<string>();
      while (current && !visited.has(current)) {
        visited.add(current);
        const family = byId.get(current);
        if (!family || !family.active) break;
        shown.add(current);
        current = family.parentId ?? null;
      }
    }
    return shown;
  });

  private readonly childrenByParent = computed(() => {
    const withStock = this.familiesWithStock();
    const map = new Map<string | null, ArticleFamily[]>();
    const sorted = [...this.families()]
      .filter((family) => family.active && withStock.has(family.id))
      .sort((a, b) => a.sortOrder - b.sortOrder || a.name.localeCompare(b.name, 'pt-PT'));
    for (const family of sorted) {
      const parentId = family.parentId && withStock.has(family.parentId) ? family.parentId : null;
      const list = map.get(parentId) ?? [];
      list.push(family);
      map.set(parentId, list);
    }
    return map;
  });

  private readonly descendantsByFamily = computed(() => {
    const children = this.childrenByParent();
    const result = new Map<string, Set<string>>();
    const collect = (id: string, visited: Set<string>): Set<string> => {
      const cached = result.get(id);
      if (cached) return cached;
      const set = new Set<string>([id]);
      if (visited.has(id)) return set;
      visited.add(id);
      for (const child of children.get(id) ?? []) {
        for (const desc of collect(child.id, visited)) {
          set.add(desc);
        }
      }
      result.set(id, set);
      return set;
    };
    for (const family of this.families()) {
      if (family.active && this.familiesWithStock().has(family.id)) {
        collect(family.id, new Set<string>());
      }
    }
    return result;
  });

  protected readonly rootFamilies = computed(() => this.childrenByParent().get(null) ?? []);

  protected readonly hasUnassignedArticles = computed(() =>
    this.articles().some((article) => !article.familyId),
  );

  protected readonly showFamilyChips = computed(() => this.rootFamilies().length > 0);

  protected readonly hasMultipleKinds = computed(() => {
    let hasService = false;
    let hasProduct = false;
    for (const article of this.articles()) {
      if (article.kind === 'Service') hasService = true;
      else if (article.kind === 'Product') hasProduct = true;
      if (hasService && hasProduct) return true;
    }
    return false;
  });

  private readonly selectedFamilyBranch = computed(() => {
    const selected = this.selectedFamilyId();
    if (!selected || selected === this.noFamilyId) return [];
    const byId = this.familyById();
    const branch: ArticleFamily[] = [];
    let current: string | null = selected;
    const visited = new Set<string>();
    while (current && !visited.has(current)) {
      visited.add(current);
      const family = byId.get(current);
      if (!family || !family.active) break;
      branch.unshift(family);
      current = family.parentId ?? null;
    }
    return branch;
  });

  protected readonly selectedRootFamilyId = computed(
    () => this.selectedFamilyBranch()[0]?.id ?? null,
  );

  protected readonly subfamilyFilter = computed<{
    parent: ArticleFamily;
    children: ArticleFamily[];
  } | null>(() => {
    const branch = this.selectedFamilyBranch();
    if (!branch.length) return null;
    const childrenMap = this.childrenByParent();
    const current = branch[branch.length - 1];
    const directChildren = childrenMap.get(current.id) ?? [];
    if (directChildren.length > 0) {
      return { parent: current, children: directChildren };
    }
    if (branch.length >= 2) {
      const parent = branch[branch.length - 2];
      const siblings = childrenMap.get(parent.id) ?? [];
      if (siblings.length > 0) {
        return { parent, children: siblings };
      }
    }
    return null;
  });

  protected readonly filteredArticles = computed(() => {
    const query = plain(this.search().trim());
    if (query) {
      return this.articles().filter((x) => plain(`${x.name} ${x.code ?? ''}`).includes(query));
    }
    const kind = this.selectedKind();
    const familyId = this.selectedFamilyId();
    const allowedFamilies =
      familyId && familyId !== this.noFamilyId ? this.descendantsByFamily().get(familyId) : null;
    return this.articles().filter((article) => {
      if (kind !== 'all' && article.kind !== kind) return false;
      if (familyId === this.noFamilyId) return !article.familyId;
      if (allowedFamilies) return !!article.familyId && allowedFamilies.has(article.familyId);
      return true;
    });
  });

  protected readonly tiles = computed(() => ({
    articles: this.filteredArticles(),
  }));

  protected readonly pageSize = computed(() =>
    this.compact() ? TILES_PER_PAGE_COMPACT : TILES_PER_PAGE_WIDE,
  );
  protected readonly tileCount = computed(() => this.filteredArticles().length);
  // Clamped: resizing the window or a smaller catalog must never leave an empty page.
  protected readonly page = computed(() =>
    Math.min(this.requestedPage(), Math.max(1, Math.ceil(this.tileCount() / this.pageSize()))),
  );
  protected readonly pageTiles = computed(() => {
    const articles = this.filteredArticles();
    const start = (this.page() - 1) * this.pageSize();
    return {
      articles: articles.slice(start, start + this.pageSize()),
    };
  });

  ngOnInit(): void {
    // A basket is a draft even when it contains no editable form fields.
    this.reloadProtection.register(
      () => this.busy() || this.cart().length > 0 || this.frozen(),
      this.destroyRef,
    );
    this.destroyRef.onDestroy(() => {
      this.destroyed = true;
      this.decideDeparture(true);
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
    this.restoreAttempt();
    this.route.queryParamMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((params) => {
      void this.handleClienteQueryParam(params.get('cliente'));
    });
    void this.load();
  }

  confirmLeaving(): boolean | Promise<boolean> {
    if (this.establishmentChanging()) return this.switchFromClinic !== this.context()?.clinicId;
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
    if (!(await this.confirmLeaving()) || this.destroyed) return false;
    this.switchFromClinic = this.context()?.clinicId;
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

  protected goToPage(page: number): void {
    this.requestedPage.set(page);
  }

  protected changeSearch(text: string): void {
    this.search.set(text);
    this.requestedPage.set(1);
  }

  protected async load(): Promise<void> {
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

  protected async loadOpening(force = false): Promise<void> {
    await this.cashState.loadOpening({ force });
  }

  protected selectFamily(familyId: string | null): void {
    const next = familyId !== null && this.selectedFamilyId() === familyId ? null : familyId;
    this.selectedFamilyId.set(next);
    this.requestedPage.set(1);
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
    this.selectedKind.set(kind);
    this.requestedPage.set(1);
  }

  protected clearSearch(): void {
    this.changeSearch('');
    setTimeout(() => document.getElementById('pos-search-input')?.focus());
  }

  protected clearFilters(): void {
    this.selectedKind.set('all');
    this.selectedFamilyId.set(null);
    this.requestedPage.set(1);
    setTimeout(() => document.getElementById('pos-search-input')?.focus());
  }

  protected cartQuantity(articleId: string): number {
    return this.cartQuantityByArticle().get(articleId) ?? 0;
  }

  protected clearCart(): void {
    if (this.frozen()) return;
    this.changeBasket(() => []);
  }

  protected scrollToBasket(): void {
    const basket = document.getElementById('pos-basket');
    basket?.scrollIntoView({ behavior: 'smooth', block: 'start' });
    basket?.focus({ preventScroll: true });
  }

  protected familyName(familyId?: string | null): string | null {
    if (!familyId) return null;
    return this.familyById().get(familyId)?.name ?? null;
  }

  protected add(article: Article): void {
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

  protected setQuantity(line: CartLine, quantity: number): void {
    if (this.frozen()) return;
    const next = Math.min(Math.trunc(quantity), MAX_QUANTITY);
    this.changeBasket((cart) =>
      next >= 1
        ? cart.map((x) => (x === line ? { ...x, quantity: next } : x))
        : cart.filter((x) => x !== line),
    );
  }

  protected searchPatients(query: string): void {
    this.patientQuery.set(query);
    this.patientResults.set([]);
    this.patientError.set('');
    this.searchingPatients.set(query.trim().length >= 2);
    this.patientSearch.next(query.trim());
  }

  protected chooseSearchResult(patient: Patient): void {
    if (this.choosingPatient() && this.patientResults().includes(patient)) {
      this.choosePatient(patient);
    }
  }

  protected backToPatientSearch(): void {
    this.creatingPatient.set(false);
    this.searchPatients(this.patientQuery());
  }

  protected startNewPatient(): void {
    const typed = this.patientQuery().trim();
    this.newPatient.set({ name: /\p{L}/u.test(typed) ? typed : '', phone: '', taxNumber: '' });
    this.searchPatients('');
    this.patientQuery.set(typed);
    this.creatingPatient.set(true);
  }

  protected changeNewPatient(field: 'name' | 'phone' | 'taxNumber', value: string): void {
    this.newPatient.update((current) => ({ ...current, [field]: value }));
  }

  protected readonly invalidNewPatientPhone = computed(() => {
    const phone = this.newPatient().phone.trim();
    if (!phone) return false;
    const { code, number } = splitPhone(formatInternationalPhone(DEFAULT_COUNTRY_CODE, phone));
    return !isValidNationalPhone(code, number);
  });

  protected async createPatient(): Promise<void> {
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

  protected openPatientDialog(): void {
    if (this.frozen() || this.busy()) return;
    this.patientError.set('');
    this.confirmPatientDiscard.set(false);
    this.choosingPatient.set(true);
  }

  protected hasPatientDialogDraft(): boolean {
    return this.creatingPatient()
      ? Object.values(this.newPatient()).some((value) => value.trim().length > 0)
      : false;
  }

  protected requestClosePatientDialog(): void {
    if (this.busy()) return;
    if (this.hasPatientDialogDraft()) {
      this.confirmPatientDiscard.set(true);
      return;
    }
    this.closePatientDialog();
  }

  protected discardPatientDialog(): void {
    this.confirmPatientDiscard.set(false);
    this.closePatientDialog();
  }

  protected closePatientDialog(): void {
    if (this.busy()) return;
    this.resetPatientDialog();
  }

  private resetPatientDialog(): void {
    this.confirmPatientDiscard.set(false);
    this.choosingPatient.set(false);
    this.creatingPatient.set(false);
    this.searchPatients('');
  }

  protected choosePatient(patient: Patient | null): void {
    if (this.frozen()) return;
    this.preselectRequestId++;
    this.preselectNotice.set('');
    this.patient.set(patient);
    this.resetPatientDialog();
    this.saleKey = crypto.randomUUID();
  }

  protected ticketDate(sale: Sale): string {
    return saleTicketDate(sale.createdAt, this.session.timeZone());
  }

  protected openPayment(): void {
    this.paymentError.set('');
    if (this.needsPatientForPack()) {
      this.openPatientDialog();
      return;
    }
    this.paying.set(true);
  }

  protected async finish(): Promise<void> {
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
      this.store.save(context.userId, context.clinicId, attempt);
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

  /** Reads the sale by its key instead of assuming that an unknown result means failure. */
  protected async recover(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.paymentError.set('');
    this.recoveryAction.set('verifying');
    try {
      await this.verify();
    } finally {
      if (!this.destroyed) {
        this.busy.set(false);
        this.recoveryAction.set(null);
      }
    }
  }

  private async settle(error: unknown, retry: boolean): Promise<void> {
    if (!this.destroyed && !this.isCurrentRecoveryContext()) return;
    const cashDayClosed =
      error instanceof HttpErrorResponse &&
      error.status === 409 &&
      error.error?.code === 'SalesCashDayClosed';
    if (definitelyRejected(error) || (cashDayClosed && !retry)) {
      // A rejection can rule out this request only. A previous request may still commit.
      const attempt = this.pending();
      if (!retry && attempt) {
        this.clearAttempt(attempt.key);
        this.saleKey = crypto.randomUUID();
      }
      this.paymentError.set(errorMessage(error));
      return;
    }
    if (error instanceof HttpErrorResponse && error.status === 409) {
      const message = errorMessage(error);
      await this.verify(
        cashDayClosed ? message : `Não foi possível confirmar o registo da venda. ${message}`,
      );
      return;
    }
    this.paymentError.set(
      'Não foi possível confirmar o registo da venda. Verifique antes de repetir.',
    );
    await this.verify();
  }

  private async verify(conflictMessage?: string): Promise<void> {
    const key = this.pending()?.key ?? this.unreadableRecoveryKey();
    if (!key) return;
    if (!this.isCurrentRecoveryContext()) {
      this.recoveryNote.set('Volte ao gabinete da venda anterior para recuperar o registo.');
      return;
    }
    try {
      const sale = await firstValueFrom(this.api.saleByKey(key));
      this.confirm(sale, key);
    } catch (error) {
      if (!this.destroyed && !this.isCurrentRecoveryContext()) return;
      if (conflictMessage) this.paymentError.set(conflictMessage);
      this.showLookupResult(error);
    }
  }

  private showLookupResult(error: unknown): void {
    this.recoveryNote.set(
      error instanceof HttpErrorResponse && error.status === 404
        ? this.recoveryUnreadable()
          ? 'A venda ainda não foi encontrada. Verifique novamente ou contacte o suporte com a referência.'
          : 'A venda ainda não foi encontrada. Repita com a mesma chave.'
        : 'Não foi possível verificar a venda anterior. Tente verificar novamente.',
    );
  }

  private confirm(sale: Sale, key: string): void {
    if (!this.destroyed && !this.isCurrentRecoveryContext()) return;
    this.clearAttempt(key);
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
          this.store.clearVerified(context.userId, context.clinicId, key);
        else this.store.clear(context.userId, context.clinicId, key);
      } catch {
        /* Keep the marker: verifying it later resolves it without charging twice. */
      }
    }
    if (this.pending()?.key === key || this.unreadableRecoveryKey() === key) {
      this.pending.set(null);
      this.unreadableRecoveryKey.set(null);
      this.recoveryUnreadable.set(false);
      this.recoveryContext = null;
    }
  }

  private isCurrentRecoveryContext(context = this.context()): boolean {
    return (
      !!context &&
      this.recoveryContext?.userId === context.userId &&
      this.recoveryContext.clinicId === context.clinicId
    );
  }

  private context(): RecoveryContext | null {
    const user = this.session.user();
    const clinicId = this.session.establishmentId() ?? user?.clinicId ?? null;
    return user?.id && clinicId ? { userId: user.id, clinicId } : null;
  }

  private restoreAttempt(): void {
    const context = this.context();
    if (!context) return;
    try {
      const attempt = this.store.read(context.userId, context.clinicId);
      if (attempt) {
        this.recoveryContext = context;
        this.pending.set(attempt);
      }
    } catch {
      // Fail closed: an unreadable intention must be resolved before a new sale.
      this.recoveryUnreadable.set(true);
      this.recoveryContext = context;
      try {
        this.unreadableRecoveryKey.set(this.store.readKey(context.userId, context.clinicId));
      } catch {
        // A missing key cannot be checked against the server.
      }
    }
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

  private async handleClienteQueryParam(rawId: string | null): Promise<void> {
    const clientId = rawId?.trim() ?? '';
    if (!clientId) return;
    // Strip the patient ID immediately so it does not remain in the URL or browser history.
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { cliente: null },
      queryParamsHandling: 'merge',
      replaceUrl: true,
    });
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
