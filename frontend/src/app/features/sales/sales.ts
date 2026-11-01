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
import { euros } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import {
  Article,
  ArticleFamily,
  PAYMENT_METHOD_OPTIONS,
  Patient,
  PaymentMethod,
  Sale,
} from '../../core/models';
import { Dialog } from '../../shared/dialog';
import { Icon } from '../../shared/icon';
import { ThermalTicket } from '../../shared/thermal-ticket';
import { PageHeader } from '../../shared/ui/page-header';

interface CartLine {
  article: Article;
  quantity: number;
}

const MAX_QUANTITY = 999;
const plain = (text: string) => text.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();

@Component({
  selector: 'gf-sales',
  imports: [FormsModule, RouterLink, Dialog, Icon, PageHeader, ThermalTicket],
  templateUrl: './sales.html',
  styleUrl: './sales.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Sales implements OnInit {
  private readonly api = inject(ClinicApi);
  protected readonly session = inject(Session);

  protected readonly euros = euros;
  protected readonly methods = PAYMENT_METHOD_OPTIONS;
  protected readonly loading = signal(true);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly families = signal<ArticleFamily[]>([]);
  protected readonly articles = signal<Article[]>([]);
  protected readonly path = signal<ArticleFamily[]>([]);
  protected readonly search = signal('');
  protected readonly cart = signal<CartLine[]>([]);
  protected readonly patient = signal<Patient | null>(null);
  protected readonly choosingPatient = signal(false);
  protected readonly patientResults = signal<Patient[]>([]);
  protected readonly paying = signal(false);
  protected readonly method = signal<PaymentMethod>('Cash');
  protected readonly ticket = signal<Sale | null>(null);
  protected readonly cashClosedToday = signal(false);

  // Kept until the sale is confirmed, so a retry after a lost response cannot charge twice.
  private saleKey = crypto.randomUUID();

  protected readonly total = computed(() =>
    this.cart().reduce((sum, line) => sum + line.article.price * line.quantity, 0),
  );
  protected readonly isAdmin = computed(() => this.session.can('Clinical.Manage'));

  private readonly familiesWithStock = computed(() => {
    const parents = new Map(this.families().map((x) => [x.id, x.parentId]));
    const shown = new Set<string>();
    for (const article of this.articles()) {
      let current = article.familyId ?? null;
      while (current && !shown.has(current)) {
        shown.add(current);
        current = parents.get(current) ?? null;
      }
    }
    return shown;
  });

  protected readonly tiles = computed(() => {
    const parent = this.path().at(-1)?.id ?? null;
    const query = plain(this.search().trim());
    if (query) {
      return {
        families: [],
        articles: this.articles().filter((x) => plain(`${x.name} ${x.code ?? ''}`).includes(query)),
      };
    }
    return {
      families: this.families().filter(
        (x) => x.active && (x.parentId ?? null) === parent && this.familiesWithStock().has(x.id),
      ),
      articles: this.articles().filter((x) => (x.familyId ?? null) === parent),
    };
  });

  ngOnInit(): void {
    void this.load();
  }

  protected async load(): Promise<void> {
    this.loading.set(true);
    this.error.set('');
    try {
      const [families, articles] = await Promise.all([
        firstValueFrom(this.api.articleFamilies()),
        firstValueFrom(this.api.articles()),
      ]);
      this.families.set(families);
      this.articles.set(articles.filter((x) => x.sellable));
      // Only a reminder: selling never depends on it.
      this.api.cashOpening().subscribe({
        next: (status) => this.cashClosedToday.set(!status.opened),
        error: () => this.cashClosedToday.set(false),
      });
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.loading.set(false);
    }
  }

  protected open(family: ArticleFamily): void {
    this.path.update((path) => [...path, family]);
  }

  protected back(): void {
    this.path.update((path) => path.slice(0, -1));
  }

  protected add(article: Article): void {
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
    const next = Math.min(Math.trunc(quantity), MAX_QUANTITY);
    this.changeBasket((cart) =>
      next >= 1
        ? cart.map((x) => (x === line ? { ...x, quantity: next } : x))
        : cart.filter((x) => x !== line),
    );
  }

  protected async searchPatients(query: string): Promise<void> {
    if (query.trim().length < 2) {
      this.patientResults.set([]);
      return;
    }
    try {
      this.patientResults.set(await firstValueFrom(this.api.patients(query.trim())));
    } catch (error) {
      this.error.set(errorMessage(error));
    }
  }

  protected choosePatient(patient: Patient | null): void {
    this.patient.set(patient);
    this.choosingPatient.set(false);
    this.patientResults.set([]);
    this.saleKey = crypto.randomUUID();
  }

  protected ticketDate(sale: Sale): string {
    return new Date(sale.createdAt).toLocaleString('pt-PT');
  }

  protected async finish(): Promise<void> {
    if (this.busy() || !this.cart().length) return;
    this.busy.set(true);
    this.error.set('');
    try {
      const sale = await firstValueFrom(
        this.api.sell(
          {
            method: this.method(),
            patientId: this.patient()?.id ?? null,
            items: this.cart().map((x) => ({ articleId: x.article.id, quantity: x.quantity })),
          },
          this.saleKey,
        ),
      );
      this.ticket.set(sale);
      this.paying.set(false);
      this.cart.set([]);
      this.patient.set(null);
      this.saleKey = crypto.randomUUID();
    } catch (error) {
      this.error.set(errorMessage(error));
      this.paying.set(false);
    } finally {
      this.busy.set(false);
    }
  }

  private changeBasket(change: (cart: CartLine[]) => CartLine[]): void {
    this.cart.update(change);
    this.saleKey = crypto.randomUUID();
  }
}
