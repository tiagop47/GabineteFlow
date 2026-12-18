import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { ReactiveFormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { tap } from 'rxjs';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { Patient, XdSyncResult } from '../../core/models';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { PagedList } from '../../core/paged-list';
import { Pagination } from '../../shared/pagination';
import { Icon } from '../../shared/icon';
import { LoadError } from '../../shared/load-error';
import { UnsavedLeaveDialog } from '../../shared/unsaved-leave-dialog';
import { PatientEditor } from './patient-editor';
import { PatientListState } from './patient-list-state';
import { XdContactIssues } from './xd-contact-issues';
import { XdImport } from './xd-import';
import { XdSync } from './xd-sync';
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';

@Component({
  selector: 'gf-patients',
  imports: [
    ReactiveFormsModule,
    RouterLink,
    Icon,
    LoadError,
    PatientEditor,
    XdImport,
    XdSync,
    XdContactIssues,
    Pagination,
    PageHeader,
    UnsavedLeaveDialog,
    ...UI_PRIMITIVES,
  ],
  templateUrl: './patients.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Patients {
  private readonly api = inject(ClinicApi);
  private readonly router = inject(Router);
  private readonly listState = inject(PatientListState);
  protected readonly session = inject(Session);
  protected readonly departure = new DraftDeparture();
  private readonly patientEditor = viewChild(PatientEditor);
  protected readonly archivedOnly = signal(false);
  protected readonly initialLoad = signal(true);
  private readonly requestedQuery = signal('');
  protected readonly list = new PagedList((query, page, size) => {
    this.requestedQuery.set(query);
    return this.api
      .patientsPage(query, page, size, this.session.isAdmin() && this.archivedOnly())
      .pipe(
        tap({
          next: () => this.initialLoad.set(false),
          error: () => this.initialLoad.set(false),
        }),
      );
  }, this.listState);
  protected readonly searchQuery = toSignal(this.list.query.valueChanges, {
    initialValue: this.list.query.value,
  });
  protected readonly creationQuery = signal('');
  private readonly isNumericCreationQuery = computed(() =>
    /^\+?\d[\d ().-]*$/.test(this.creationQuery().trim()),
  );
  protected readonly creationName = computed(() =>
    this.isNumericCreationQuery() ? '' : this.creationQuery().trim(),
  );
  protected readonly creationPhone = computed(() => {
    const query = this.creationQuery().trim();
    if (!this.isNumericCreationQuery()) return '';
    if (query.startsWith('+') || query.startsWith('00')) return query;
    const digits = query.replace(/\D/g, '');
    return /^9\d{8}$/.test(digits) ? query : '';
  });
  protected readonly creationTaxNumber = computed(() => {
    const query = this.creationQuery().trim();
    if (!this.isNumericCreationQuery() || query.startsWith('+') || query.startsWith('00'))
      return '';
    const digits = query.replace(/\D/g, '');
    return /^[123568]\d{8}$/.test(digits) ? digits : '';
  });
  protected readonly updatingResults = computed(
    () => this.list.loading() || this.searchQuery() !== this.requestedQuery(),
  );
  protected readonly editor = signal(false);
  protected readonly importing = signal(false);
  protected readonly xdAvailable = signal(false);
  protected readonly syncing = signal(false);
  protected readonly syncMessage = signal('');
  protected readonly issuesRefresh = signal(0);
  protected readonly skeletonRows = [1, 2, 3, 4, 5];

  constructor() {
    this.api
      .capabilities()
      .pipe(takeUntilDestroyed(inject(DestroyRef)))
      .subscribe({
        next: (c) => {
          this.xdAvailable.set(c.customerRead);
        },
        error: () => {
          this.xdAvailable.set(false);
        },
      });
  }

  hasUnsavedChanges(): boolean {
    return this.patientEditor()?.hasUnsavedChanges() ?? false;
  }

  requestLeaveConfirmation() {
    return this.departure.request();
  }

  protected openEditor(query = ''): void {
    this.creationQuery.set(query);
    this.editor.set(true);
  }

  protected synced(res: XdSyncResult): void {
    this.syncing.set(false);
    const parts = [
      res.imported > 0 || res.linked > 0
        ? `${res.imported} novos clientes importados e ${res.linked} fichas ligadas do XD.`
        : `Todos os ${res.totalXd} clientes do XD já estão sincronizados.`,
    ];
    if (res.contactsUpdated)
      parts.push(`${res.contactsUpdated} contactos atualizados a partir do XD.`);
    if (res.contactsWritten) parts.push(`${res.contactsWritten} contactos atualizados no XD.`);
    if (res.needsReview)
      parts.push(`${res.needsReview} ficaram por rever: confirme a ligação na ficha.`);
    if (res.withoutMobile)
      parts.push(`${res.withoutMobile} clientes do XD não têm telemóvel para SMS.`);
    this.syncMessage.set(parts.join(' '));
    this.issuesRefresh.update((value) => value + 1);
    this.list.reload();
  }

  protected toggleArchived(): void {
    if (!this.session.isAdmin()) return;
    this.archivedOnly.update((value) => !value);
    this.list.reload(true);
  }

  protected created(patient: Patient): void {
    this.editor.set(false);
    this.importing.set(false);
    void this.router.navigate(['/pacientes', patient.id]);
  }
}
