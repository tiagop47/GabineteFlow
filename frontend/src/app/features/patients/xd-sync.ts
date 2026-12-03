import { UiButton } from '../../shared/ui/primitives';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  inject,
  output,
  signal,
} from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { Subscription } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { errorMessage } from '../../core/errors';
import { Patient, XdSyncPreview, XdSyncResult } from '../../core/models';
import { Dialog } from '../../shared/dialog';
import { Pagination } from '../../shared/pagination';

/** Shows what importing would do; nothing is written until the person confirms. */
@Component({
  selector: 'gf-xd-sync',
  imports: [UiButton, Dialog, Pagination],
  templateUrl: './xd-sync.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class XdSync {
  readonly closed = output<void>();
  readonly synced = output<XdSyncResult>();
  private readonly api = inject(ClinicApi);
  private readonly destroyRef = inject(DestroyRef);

  protected readonly preview = signal<XdSyncPreview | null>(null);
  protected readonly loading = signal(true);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly planChanged = signal(false);
  protected readonly showAppOnly = signal(false);
  protected readonly appOnly = signal<Patient[]>([]);
  protected readonly appOnlyPage = signal(1);
  protected readonly appOnlyTotal = signal(0);
  protected readonly appOnlyLoading = signal(false);
  protected readonly appOnlyError = signal('');
  protected readonly appOnlyRequestedPage = signal(1);

  private destroyed = false;
  private previewSeq = 0;
  private appOnlySeq = 0;
  private previewSub: Subscription | null = null;
  private appOnlySub: Subscription | null = null;
  private syncSub: Subscription | null = null;

  constructor() {
    this.destroyRef.onDestroy(() => {
      this.destroyed = true;
      this.previewSub?.unsubscribe();
      this.appOnlySub?.unsubscribe();
      this.syncSub?.unsubscribe();
    });
    this.load();
  }

  protected retry(): void {
    if (this.loading()) return;
    this.load();
  }

  private load(): void {
    this.previewSub?.unsubscribe();
    const seq = ++this.previewSeq;
    this.loading.set(true);
    this.error.set('');
    this.previewSub = this.api.xdSyncPreview().subscribe({
      next: (result) => {
        if (this.destroyed || seq !== this.previewSeq) return;
        this.preview.set(result);
        this.loading.set(false);
      },
      error: (error) => {
        if (this.destroyed || seq !== this.previewSeq) return;
        this.error.set(errorMessage(error));
        this.loading.set(false);
      },
    });
  }

  protected loadAppOnly(page: number): void {
    this.showAppOnly.set(true);
    this.appOnlyRequestedPage.set(page);
    this.appOnlyLoading.set(true);
    this.appOnlyError.set('');
    this.appOnlySub?.unsubscribe();
    const seq = ++this.appOnlySeq;
    this.appOnlySub = this.api.patientsNotInXd(page, 10).subscribe({
      next: (result) => {
        if (this.destroyed || seq !== this.appOnlySeq) return;
        this.appOnly.set(result.items);
        this.appOnlyPage.set(result.page);
        this.appOnlyTotal.set(result.totalCount);
        this.appOnlyLoading.set(false);
      },
      error: (error) => {
        if (this.destroyed || seq !== this.appOnlySeq) return;
        this.appOnlyError.set(errorMessage(error));
        this.appOnlyLoading.set(false);
      },
    });
  }

  protected confirm(): void {
    const plan = this.preview();
    if (this.busy() || this.loading() || !plan) return;
    this.busy.set(true);
    this.error.set('');
    this.syncSub?.unsubscribe();
    this.syncSub = this.api.syncXdCustomers(plan.planToken).subscribe({
      next: (result) => {
        if (this.destroyed) return;
        this.busy.set(false);
        this.synced.emit(result);
      },
      error: (error) => {
        if (this.destroyed) return;
        this.busy.set(false);
        if (
          error instanceof HttpErrorResponse &&
          error.status === 409 &&
          error.error?.code === 'XdSyncPlanChanged'
        ) {
          this.planChanged.set(true);
          this.preview.set(null);
          this.showAppOnly.set(false);
          this.load();
        } else {
          this.error.set(errorMessage(error));
        }
      },
    });
  }
}
