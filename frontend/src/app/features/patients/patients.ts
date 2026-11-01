import { ChangeDetectionStrategy, Component, DestroyRef, inject, signal } from '@angular/core';
import { ReactiveFormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Patient } from '../../core/models';
import { PagedList } from '../../core/paged-list';
import { Pagination } from '../../shared/pagination';
import { Icon } from '../../shared/icon';
import { errorMessage } from '../../core/errors';
import { PatientEditor } from './patient-editor';
import { XdImport } from './xd-import';
import { PageHeader } from '../../shared/ui/page-header';

@Component({
  selector: 'gf-patients',
  imports: [ReactiveFormsModule, RouterLink, Icon, PatientEditor, XdImport, Pagination, PageHeader],
  templateUrl: './patients.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Patients {
  private readonly api = inject(ClinicApi);
  private readonly router = inject(Router);
  protected readonly list = new PagedList((query, page, size) =>
    this.api.patientsPage(query, page, size),
  );
  protected readonly editor = signal(false);
  protected readonly importing = signal(false);
  protected readonly xdAvailable = signal(false);
  protected readonly syncing = signal(false);
  protected readonly syncMessage = signal('');
  protected readonly syncError = signal('');

  constructor() {
    this.api
      .capabilities()
      .pipe(takeUntilDestroyed(inject(DestroyRef)))
      .subscribe({
        next: (c) => this.xdAvailable.set(c.customerRead),
        error: () => this.xdAvailable.set(false),
      });
  }

  protected async syncXd(): Promise<void> {
    if (this.syncing()) return;
    this.syncing.set(true);
    this.syncMessage.set('');
    this.syncError.set('');
    try {
      const res = await firstValueFrom(this.api.syncXdCustomers());
      const review = res.needsReview
        ? ` ${res.needsReview} ficaram por rever: confirme a ligação na ficha.`
        : '';
      this.syncMessage.set(
        (res.imported > 0 || res.linked > 0
          ? `${res.imported} novos clientes importados e ${res.linked} fichas ligadas do XD.`
          : `Todos os ${res.totalXd} clientes do XD já estão sincronizados.`) + review,
      );
      this.list.reload();
    } catch (e) {
      this.syncError.set(errorMessage(e));
    } finally {
      this.syncing.set(false);
    }
  }

  protected created(patient: Patient): void {
    this.editor.set(false);
    this.importing.set(false);
    void this.router.navigate(['/pacientes', patient.id]);
  }
}
