import { UiButton } from '../../shared/ui/primitives';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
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
  of,
  switchMap,
} from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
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
  protected readonly query = new FormControl('', { nonNullable: true });
  protected readonly customers = signal<XdCustomer[]>([]);
  protected readonly selected = signal<XdCustomer | null>(null);
  protected readonly busy = signal(false);
  protected readonly loading = signal(false);
  protected readonly searched = signal(false);
  protected readonly error = signal('');
  protected readonly confirmDiscard = signal(false);
  constructor() {
    this.query.valueChanges
      .pipe(
        debounceTime(300),
        distinctUntilChanged(),
        switchMap((query) => {
          this.error.set('');
          this.selected.set(null);
          this.searched.set(query.trim().length >= 2);
          if (query.trim().length < 2) {
            this.loading.set(false);
            return of([]);
          }
          this.loading.set(true);
          return this.api.xdCustomers(query.trim()).pipe(
            catchError((error) => {
              this.error.set(errorMessage(error));
              return of([]);
            }),
          );
        }),
        takeUntilDestroyed(inject(DestroyRef)),
      )
      .subscribe((customers) => {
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

  async import(): Promise<void> {
    const selected = this.selected();
    if (!selected || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      this.saved.emit(await firstValueFrom(this.api.importPatient(selected.id)));
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
