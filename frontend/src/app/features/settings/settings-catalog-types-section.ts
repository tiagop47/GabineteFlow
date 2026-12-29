import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
} from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { errorDetails } from '../../core/errors';
import { CatalogType } from '../../core/models';
import { ErrorReference } from '../../shared/error-reference';
import { Icon } from '../../shared/icon';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { ToastService } from '../../shared/ui/toast';

@Component({
  selector: 'gf-settings-catalog-types-section',
  imports: [ReactiveFormsModule, Icon, ErrorReference, UI_PRIMITIVES],
  templateUrl: './settings-catalog-types-section.html',
  styleUrl: './settings-catalog-types-section.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
})
export class SettingsCatalogTypesSection {
  readonly types = input.required<readonly CatalogType[]>();
  readonly loadError = input('');
  readonly loadErrorRef = input<string | null>(null);
  readonly reloadRequested = output<void>();
  readonly typeCreated = output<CatalogType>();

  private readonly api = inject(ClinicApi);
  private readonly fb = inject(FormBuilder);
  private readonly toast = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly session = inject(Session);
  private typeOpSeq = 0;

  protected readonly notice = signal('');
  protected readonly actionError = signal('');
  protected readonly actionErrorRef = signal<string | null>(null);
  protected readonly typesError = computed(() => this.actionError() || this.loadError());
  protected readonly typesErrorRef = computed(() =>
    this.actionError() ? this.actionErrorRef() : this.loadErrorRef(),
  );
  protected readonly editingType = signal<CatalogType | null>(null);
  protected readonly savingType = signal(false);
  protected readonly togglingTypeId = signal<string | null>(null);
  protected readonly typeFormOpen = signal(false);
  protected readonly selectedKind = signal<CatalogType['kind']>('Service');
  protected readonly typeForm = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
  });
  protected readonly filteredTypes = computed(() =>
    this.types().filter((type) => type.kind === this.selectedKind()),
  );

  constructor() {
    // Keep the open edit form aligned when parent reloads catalog types with a newer version.
    effect(() => {
      const list = this.types();
      const current = untracked(() => this.editingType());
      if (!current) return;
      const refreshed = list.find((t) => t.id === current.id);
      if (!refreshed) untracked(() => this.cancelType());
      else if (refreshed.version > current.version) untracked(() => this.editType(refreshed));
    });
  }

  hasUnsavedChanges(): boolean {
    return this.typeFormOpen() && this.typeForm.dirty;
  }

  protected retryLoadTypes(): void {
    this.actionError.set('');
    this.actionErrorRef.set(null);
    this.reloadRequested.emit();
  }

  protected selectKind(kind: CatalogType['kind']): void {
    if (this.selectedKind() === kind) return;
    if (this.editingType()) this.cancelType();
    this.selectedKind.set(kind);
  }

  protected onKindTabKeydown(
    event: KeyboardEvent,
    serviceTab: HTMLButtonElement,
    practitionerTab: HTMLButtonElement,
  ): void {
    let kind: CatalogType['kind'];
    switch (event.key) {
      case 'Home':
        kind = 'Service';
        break;
      case 'End':
        kind = 'Practitioner';
        break;
      case 'ArrowLeft':
      case 'ArrowRight':
        kind = this.selectedKind() === 'Service' ? 'Practitioner' : 'Service';
        break;
      default:
        return;
    }
    event.preventDefault();
    this.selectKind(kind);
    const tab = kind === 'Service' ? serviceTab : practitionerTab;
    tab.focus();
  }

  protected async toggleTypeActive(type: CatalogType): Promise<void> {
    if (this.savingType() || this.togglingTypeId()) return;
    const seq = ++this.typeOpSeq;
    this.savingType.set(true);
    this.togglingTypeId.set(type.id);
    this.actionError.set('');
    this.actionErrorRef.set(null);
    this.notice.set('');
    const nextActive = type.active === false;
    const epoch = this.session.contextEpoch();
    try {
      const updated = await firstValueFrom(this.api.setCatalogTypeActive(type, nextActive));
      if (this.isActiveContext(epoch)) {
        if (this.editingType()?.id === type.id) {
          if (updated?.id === type.id) this.editingType.set(updated);
          else this.cancelType();
        }
        this.reloadRequested.emit();
        this.showSuccess(
          nextActive ? `Tipo «${type.name}» restaurado.` : `Tipo «${type.name}» arquivado.`,
        );
      }
    } catch (error) {
      if (this.isActiveContext(epoch)) this.setError(error);
    } finally {
      if (!this.destroyRef.destroyed && seq === this.typeOpSeq) {
        this.togglingTypeId.set(null);
        this.savingType.set(false);
      }
    }
  }

  protected editType(type: CatalogType): void {
    this.editingType.set(type);
    this.typeForm.reset({ name: type.name });
    this.typeFormOpen.set(true);
  }

  protected newType(): void {
    this.editingType.set(null);
    this.typeForm.reset();
    this.typeFormOpen.set(true);
  }

  protected cancelType(): void {
    this.editingType.set(null);
    this.typeForm.reset();
    this.typeFormOpen.set(false);
  }

  protected async saveType(): Promise<void> {
    this.typeForm.markAllAsTouched();
    if (this.typeForm.invalid || this.savingType()) return;
    const seq = ++this.typeOpSeq;
    this.savingType.set(true);
    this.actionError.set('');
    this.actionErrorRef.set(null);
    this.notice.set('');
    const editing = this.editingType();
    const kind = editing?.kind ?? this.selectedKind();
    const epoch = this.session.contextEpoch();
    try {
      await firstValueFrom(
        this.api.saveCatalogType({ kind, name: this.typeForm.controls.name.value }, editing),
      );
      if (this.isActiveContext(epoch)) {
        this.cancelType();
        this.reloadRequested.emit();
        this.showSuccess('Tipo guardado.');
      }
    } catch (error) {
      if (this.isActiveContext(epoch)) this.setError(error);
    } finally {
      if (!this.destroyRef.destroyed && seq === this.typeOpSeq) this.savingType.set(false);
    }
  }

  protected async createPresetType(kind: CatalogType['kind'], name: string): Promise<void> {
    if (this.savingType()) return;
    const seq = ++this.typeOpSeq;
    this.savingType.set(true);
    this.actionError.set('');
    this.actionErrorRef.set(null);
    const epoch = this.session.contextEpoch();
    try {
      const created = await firstValueFrom(this.api.saveCatalogType({ kind, name }, null));
      if (this.isActiveContext(epoch)) {
        this.typeCreated.emit(created);
        this.showSuccess(`Tipo «${created.name}» adicionado ao catálogo.`);
      }
    } catch (error) {
      if (this.isActiveContext(epoch)) this.setError(error);
    } finally {
      if (!this.destroyRef.destroyed && seq === this.typeOpSeq) this.savingType.set(false);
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
    this.actionError.set(details.message);
    this.actionErrorRef.set(details.reference);
  }
}
