import { UiButton } from '../../shared/ui/primitives';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  effect,
  inject,
  output,
  signal,
} from '@angular/core';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import {
  catchError,
  debounceTime,
  distinctUntilChanged,
  firstValueFrom,
  map,
  of,
  switchMap,
} from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { Patient, XdCustomer } from '../../core/models';
import { errorMessage } from '../../core/errors';
import { Dialog } from '../../shared/dialog';
@Component({
  selector: 'gf-xd-import',
  imports: [UiButton, Dialog, ReactiveFormsModule],
  templateUrl: './xd-import.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class XdImport {
  readonly closed = output<void>();
  readonly saved = output<Patient>();
  private readonly api = inject(ClinicApi);
  private readonly destroyRef = inject(DestroyRef);
  private readonly session = inject(Session);
  private importSeq = 0;
  private resultsEpoch = this.session.contextEpoch();
  protected readonly query = new FormControl('', { nonNullable: true });
  protected readonly customers = signal<XdCustomer[]>([]);
  protected readonly selected = signal<XdCustomer | null>(null);
  protected readonly busy = signal(false);
  protected readonly loading = signal(false);
  protected readonly searched = signal(false);
  protected readonly error = signal('');
  protected readonly confirmDiscard = signal(false);
  constructor() {
    let lastContextEpoch = this.session.contextEpoch();
    effect(() => {
      const epoch = this.session.contextEpoch();
      if (epoch === lastContextEpoch) return;
      lastContextEpoch = epoch;
      this.customers.set([]);
      this.selected.set(null);
      this.loading.set(false);
      this.searched.set(false);
      this.error.set('');
      this.resultsEpoch = this.session.contextEpoch();
    });
    this.query.valueChanges
      .pipe(
        debounceTime(300),
        distinctUntilChanged(),
        switchMap((query) => {
          const epoch = this.session.contextEpoch();
          this.error.set('');
          this.selected.set(null);
          this.searched.set(query.trim().length >= 2);
          if (query.trim().length < 2) {
            this.loading.set(false);
            return of({ epoch, customers: [] as XdCustomer[] });
          }
          this.loading.set(true);
          return this.api.xdCustomers(query.trim()).pipe(
            catchError((error) => {
              if (this.isActiveContext(epoch)) this.error.set(errorMessage(error));
              return of([] as XdCustomer[]);
            }),
            map((customers) => ({ epoch, customers })),
          );
        }),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe(({ epoch, customers }) => {
        if (!this.isActiveContext(epoch)) {
          this.loading.set(false);
          return;
        }
        this.resultsEpoch = epoch;
        this.customers.set(customers);
        this.loading.set(false);
      });
  }
  protected requestClose(): void {
    if (this.busy()) return;
    if (this.query.value.trim().length > 0 || this.selected()) {
      this.confirmDiscard.set(true);
      return;
    }
    this.closed.emit();
  }

  protected discardAndClose(): void {
    this.confirmDiscard.set(false);
    this.closed.emit();
  }

  private isActiveContext(epoch: number): boolean {
    return !this.destroyRef.destroyed && this.session.contextEpoch() === epoch;
  }

  async import(): Promise<void> {
    if (this.resultsEpoch !== this.session.contextEpoch()) return;
    const selected = this.selected();
    if (!selected || this.busy()) return;
    const epoch = this.session.contextEpoch();
    const seq = ++this.importSeq;
    this.busy.set(true);
    this.error.set('');
    try {
      const patient = await firstValueFrom(this.api.importPatient(selected.id));
      if (this.isActiveContext(epoch)) this.saved.emit(patient);
    } catch (error) {
      if (this.isActiveContext(epoch)) this.error.set(errorMessage(error));
    } finally {
      if (!this.destroyRef.destroyed && seq === this.importSeq) this.busy.set(false);
    }
  }
}
