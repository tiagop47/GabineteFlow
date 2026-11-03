import { ChangeDetectionStrategy, Component, inject, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { errorMessage } from '../../core/errors';
import { Patient, XdSyncPreview, XdSyncResult } from '../../core/models';
import { Dialog } from '../../shared/dialog';
import { Pagination } from '../../shared/pagination';

/** Shows what importing would do; nothing is written until the person confirms. */
@Component({
  selector: 'gf-xd-sync',
  imports: [Dialog, Pagination],
  templateUrl: './xd-sync.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class XdSync {
  readonly closed = output<void>();
  readonly synced = output<XdSyncResult>();
  private readonly api = inject(ClinicApi);
  protected readonly preview = signal<XdSyncPreview | null>(null);
  protected readonly loading = signal(true);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly showAppOnly = signal(false);
  protected readonly appOnly = signal<Patient[]>([]);
  protected readonly appOnlyPage = signal(1);
  protected readonly appOnlyTotal = signal(0);

  constructor() {
    void this.load();
  }

  private async load(): Promise<void> {
    try {
      this.preview.set(await firstValueFrom(this.api.xdSyncPreview()));
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.loading.set(false);
    }
  }

  protected async loadAppOnly(page: number): Promise<void> {
    this.showAppOnly.set(true);
    try {
      const result = await firstValueFrom(this.api.patientsNotInXd(page, 10));
      this.appOnly.set(result.items);
      this.appOnlyPage.set(result.page);
      this.appOnlyTotal.set(result.totalCount);
    } catch (error) {
      this.error.set(errorMessage(error));
    }
  }

  protected async confirm(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      this.synced.emit(await firstValueFrom(this.api.syncXdCustomers()));
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
