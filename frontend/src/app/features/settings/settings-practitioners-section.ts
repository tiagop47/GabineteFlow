import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { firstValueFrom, of } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { errorDetails } from '../../core/errors';
import { CatalogType, Practitioner } from '../../core/models';
import { PagedList } from '../../core/paged-list';
import { ErrorReference } from '../../shared/error-reference';
import { Icon } from '../../shared/icon';
import { Pagination } from '../../shared/pagination';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { ToastService } from '../../shared/ui/toast';
import { AvailabilityEditor } from '../availability/availability-editor';

@Component({
  selector: 'gf-settings-practitioners-section',
  imports: [
    ReactiveFormsModule,
    RouterLink,
    Icon,
    ErrorReference,
    Pagination,
    AvailabilityEditor,
    UI_PRIMITIVES,
  ],
  templateUrl: './settings-practitioners-section.html',
  styleUrl: './settings-practitioners-section.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
})
export class SettingsPractitionersSection {
  readonly types = input.required<readonly CatalogType[]>();
  readonly catalogTypeCreated = output<CatalogType>();

  private readonly api = inject(ClinicApi);
  private readonly fb = inject(FormBuilder);
  private readonly toast = inject(ToastService);
  protected readonly session = inject(Session);
  private readonly destroyRef = inject(DestroyRef);
  private readonly availabilityEditor = viewChild(AvailabilityEditor);

  protected readonly skeletonRows = [1, 2, 3];
  protected readonly notice = signal('');
  protected readonly availabilityPractitioner = signal<Practitioner | null>(null);
  protected readonly editingPractitioner = signal<Practitioner | null>(null);
  protected readonly showPractitionerForm = signal(false);
  protected readonly practitionersError = signal('');
  protected readonly practitionersErrorRef = signal<string | null>(null);
  protected readonly savingPractitioner = signal(false);
  protected readonly showQuickPractitionerType = signal(false);
  protected readonly newPractitionerTypeName = signal('');
  protected readonly savingQuickType = signal(false);
  private quickTypeSeq = 0;
  private practitionerSaveSeq = 0;

  protected readonly practitioners = new PagedList((query, page, size) =>
    this.session.user()?.organizationId
      ? of({ items: [] as Practitioner[], page, pageSize: size, totalCount: 0, totalPages: 1 })
      : this.api.practitionersPage(query, page, size),
  );

  protected readonly practitionerForm = this.fb.nonNullable.group({
    typeId: [''],
    name: ['', [Validators.required, Validators.maxLength(100)]],
  });

  hasUnsavedChanges(): boolean {
    return (
      (this.showPractitionerForm() && this.practitionerForm.dirty) ||
      (this.availabilityEditor()?.hasUnsavedChanges() ?? false)
    );
  }

  protected practitionerTypes(currentId?: string | null): CatalogType[] {
    return this.types().filter(
      (t) =>
        t.kind === 'Practitioner' && (t.active !== false || (!!currentId && t.id === currentId)),
    );
  }

  protected typeName(id?: string | null): string {
    const found = this.types().find((t) => t.id === id);
    if (!found) return 'Sem tipo';
    return found.active === false ? `${found.name} (arquivado)` : found.name;
  }

  protected onPractitionerTypeSelect(value: string): void {
    if (value === '__NEW__') {
      this.practitionerForm.controls.typeId.setValue('');
      this.showQuickPractitionerType.set(true);
    }
  }

  protected async addQuickPractitionerType(): Promise<void> {
    const name = this.newPractitionerTypeName().trim();
    if (!name || this.savingQuickType()) return;
    const seq = ++this.quickTypeSeq;
    this.savingQuickType.set(true);
    const epoch = this.session.contextEpoch();
    try {
      const created = await firstValueFrom(
        this.api.saveCatalogType({ kind: 'Practitioner', name }, null),
      );
      if (this.isActiveContext(epoch)) {
        this.catalogTypeCreated.emit(created);
        this.practitionerForm.controls.typeId.setValue(created.id);
        this.newPractitionerTypeName.set('');
        this.showQuickPractitionerType.set(false);
        this.showSuccess(`Tipo «${created.name}» criado e selecionado com sucesso.`);
      }
    } catch (error) {
      if (this.isActiveContext(epoch)) this.setError(error);
    } finally {
      if (!this.destroyRef.destroyed && seq === this.quickTypeSeq) {
        this.savingQuickType.set(false);
      }
    }
  }

  protected editPractitioner(practitioner: Practitioner | null): void {
    this.editingPractitioner.set(practitioner);
    this.practitionerForm.reset({
      name: practitioner?.name ?? '',
      typeId: practitioner?.typeId ?? '',
    });
    this.showPractitionerForm.set(true);
  }

  protected async savePractitioner(): Promise<void> {
    if (this.session.user()?.organizationId && !this.editingPractitioner()) {
      this.practitionersError.set('Crie a conta em Funcionários e atribua acesso ao gabinete.');
      this.practitionersErrorRef.set(null);
      return;
    }
    this.practitionerForm.markAllAsTouched();
    if (this.practitionerForm.invalid || this.savingPractitioner()) return;
    const seq = ++this.practitionerSaveSeq;
    this.savingPractitioner.set(true);
    this.practitionersError.set('');
    this.practitionersErrorRef.set(null);
    this.notice.set('');
    const epoch = this.session.contextEpoch();
    try {
      const original = this.editingPractitioner();
      const value = this.practitionerForm.getRawValue();
      const data = { ...value, typeId: value.typeId || null };
      await firstValueFrom(
        original
          ? this.api.updatePractitioner(original, data)
          : this.api.createPractitioner(data.name, data.typeId),
      );
      if (this.isActiveContext(epoch)) {
        this.practitioners.reload(true);
        this.editingPractitioner.set(null);
        this.showPractitionerForm.set(false);
        this.practitionerForm.reset();
        this.showSuccess(
          original ? 'Profissional atualizado.' : 'Profissional criado. Já aparece na agenda.',
        );
      }
    } catch (error) {
      if (this.isActiveContext(epoch)) this.setError(error);
    } finally {
      if (!this.destroyRef.destroyed && seq === this.practitionerSaveSeq) {
        this.savingPractitioner.set(false);
      }
    }
  }

  private isActiveContext(epoch: number): boolean {
    return !this.destroyRef.destroyed && this.session.contextEpoch() === epoch;
  }

  private showSuccess(message: string): void {
    this.notice.set(message);
    this.toast.show(message, { tone: 'success' });
  }

  private setError(error: unknown): void {
    const details = errorDetails(error);
    this.practitionersError.set(details.message);
    this.practitionersErrorRef.set(details.reference);
  }
}
