import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  Injector,
  OnInit,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { AbstractControl, FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { debounceTime, distinctUntilChanged, firstValueFrom } from 'rxjs';
import { ActivatedRoute } from '@angular/router';
import { Session } from '../../core/auth';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { CreatedEstablishment, EstablishmentRole, TeamApi, TeamMember } from '../../core/team-api';
import { errorMessage } from '../../core/errors';
import { PageHeader } from '../../shared/ui/page-header';
import { Pagination } from '../../shared/pagination';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { UnsavedLeaveDialog } from '../../shared/unsaved-leave-dialog';
import { ToastService } from '../../shared/ui/toast';
import { TeamEstablishmentsPanel } from './team-establishments-panel';
import {
  ESTABLISHMENT_ROLE_LABELS,
  hasActiveClinicAgenda,
  TeamMemberPanel,
} from './team-member-panel';

/**
 * Same strength rule the API enforces (PasswordPolicy): any upper-case letter and 3 decimal
 * digits. Unicode property escapes match char.IsUpper/char.IsDigit, so accented capitals and
 * non-Latin digits the server accepts are not rejected here.
 */
const strongPassword = (control: AbstractControl) => {
  const value = String(control.value ?? '');
  if (!value) return null;
  return /\p{Lu}/u.test(value) && (value.match(/\p{Nd}/gu)?.length ?? 0) >= 3
    ? null
    : { weak: true };
};

@Component({
  selector: 'gf-team',
  imports: [
    ReactiveFormsModule,
    PageHeader,
    Pagination,
    TeamEstablishmentsPanel,
    TeamMemberPanel,
    UnsavedLeaveDialog,
    UI_PRIMITIVES,
  ],
  templateUrl: './team.html',
  styleUrl: './team.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Team implements OnInit {
  protected readonly skeletonRows = [1, 2, 3];
  private readonly api = inject(TeamApi);
  protected readonly session = inject(Session);
  private readonly fb = inject(FormBuilder);
  private readonly injector = inject(Injector);
  private readonly toast = inject(ToastService);
  protected readonly departure = new DraftDeparture();

  private readonly establishmentsPanel = viewChild(TeamEstablishmentsPanel);
  private readonly memberPanel = viewChild(TeamMemberPanel);
  protected readonly createPanel = viewChild<ElementRef<HTMLElement>>('createPanel');
  protected readonly createAlert = viewChild('createAlert', {
    read: ElementRef<HTMLElement>,
  });

  protected readonly mode =
    inject(ActivatedRoute, { optional: true })?.snapshot.data['mode'] ?? 'all';
  protected readonly members = signal<TeamMember[]>([]);
  /** Identifies the newest list request; a slower older response never overwrites a newer filter. */
  private listRequest = 0;
  protected readonly establishments = signal<CreatedEstablishment[]>([]);
  protected readonly establishmentsError = signal('');
  protected readonly establishmentsLoading = signal(false);
  /** Identifies the newest establishments request; a slower older response never wins. */
  private establishmentsRequest = 0;
  /** The create form stays mounted while collapsed so an unsent draft is never lost. */
  protected readonly showCreateForm = signal(false);
  protected readonly selected = signal<TeamMember | null>(null);
  protected readonly loading = signal(true);
  protected readonly listError = signal('');
  private leaderAssociation: Promise<unknown> | undefined;
  private requestedPage = 1;
  private readonly creatingMember = signal(false);
  protected readonly createError = signal('');
  protected readonly page = signal(1);
  protected readonly totalPages = signal(1);
  protected readonly totalCount = signal(0);
  protected readonly showInactive = signal(false);
  protected readonly query = this.fb.nonNullable.control('');

  protected readonly defaultActiveEstablishmentId = computed(() =>
    this.findDefaultActiveEstablishmentId(this.establishments()),
  );
  protected readonly establishmentsBusy = computed(
    () => this.creatingMember() || (this.memberPanel()?.working() ?? false),
  );
  protected readonly memberBusy = computed(
    () => this.creatingMember() || (this.establishmentsPanel()?.working() ?? false),
  );
  /** Member rows lock while the detail panel has a save or assignment in flight. */
  protected readonly memberRowLocked = computed(() => this.memberPanel()?.working() ?? false);
  protected readonly busy = computed(
    () =>
      this.creatingMember() ||
      (this.memberPanel()?.working() ?? false) ||
      (this.establishmentsPanel()?.working() ?? false),
  );

  protected readonly createForm = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    username: ['', [Validators.required, Validators.maxLength(100)]],
    email: ['', [Validators.email, Validators.maxLength(254)]],
    password: [
      '',
      [Validators.required, Validators.minLength(15), Validators.maxLength(512), strongPassword],
    ],
    establishmentId: ['', Validators.required],
    role: ['Practitioner' as EstablishmentRole, Validators.required],
    transferBufferMinutes: [0, [Validators.required, Validators.min(0), Validators.max(180)]],
  });
  protected readonly createRoleChoice = toSignal(this.createForm.controls.role.valueChanges, {
    initialValue: 'Practitioner' as EstablishmentRole,
  });

  protected readonly reloadEstablishmentsList = async (): Promise<CreatedEstablishment[]> => {
    await this.loadEstablishments();
    return this.establishments();
  };

  protected readonly reloadMembersList = async (keepPage = false): Promise<TeamMember[]> => {
    await this.load(keepPage ? this.page() : 1);
    return this.members();
  };

  constructor() {
    // Filter as the name is typed, like Clientes; load() drops answers to older queries.
    this.query.valueChanges
      .pipe(debounceTime(300), distinctUntilChanged(), takeUntilDestroyed())
      .subscribe(() => void this.load());
    this.createForm.valueChanges.pipe(takeUntilDestroyed()).subscribe(() => {
      if (this.createError()) this.createError.set('');
    });
  }

  ngOnInit(): void {
    if (this.mode !== 'establishments') void this.load();
    void this.loadEstablishments();
  }

  protected async loadEstablishments(): Promise<void> {
    const request = ++this.establishmentsRequest;
    this.establishmentsLoading.set(true);
    try {
      const all = await firstValueFrom(this.api.establishments());
      if (request !== this.establishmentsRequest) return;
      const orgId = this.session.user()?.organizationId;
      const list = orgId ? all.filter((e) => e.organizationId === orgId) : all;
      this.establishments.set(list);
      this.establishmentsError.set('');
      this.selectDefaultEstablishments(list);
    } catch (e) {
      if (request === this.establishmentsRequest) this.establishmentsError.set(errorMessage(e));
    } finally {
      if (request === this.establishmentsRequest) this.establishmentsLoading.set(false);
    }
  }

  /** Current workspace if active, else the first active one; '' when all are suspended. */
  private findDefaultActiveEstablishmentId(list: readonly CreatedEstablishment[]): string {
    const clinicId = this.session.user()?.clinicId;
    const active = list.filter((e) => e.active);
    return (active.find((e) => e.id === clinicId) ?? active[0])?.id ?? '';
  }

  /** The API rejects suspended workspaces (404), so the forms must never keep one selected. */
  private selectDefaultEstablishments(list: CreatedEstablishment[]): void {
    const fallback = this.findDefaultActiveEstablishmentId(list);
    const current = this.createForm.controls.establishmentId.value;
    if (!list.some((e) => e.id === current && e.active)) {
      this.createForm.controls.establishmentId.setValue(fallback);
    }
    this.memberPanel()?.syncDefaultEstablishment(list, fallback);
  }

  protected retryEstablishments(): void {
    if (this.establishmentsLoading()) return;
    void this.loadEstablishments();
  }

  protected onEstablishmentUpdated(updated: CreatedEstablishment): void {
    this.establishments.update((items) => items.map((e) => (e.id === updated.id ? updated : e)));
    this.selectDefaultEstablishments(this.establishments());
  }

  protected retryList(): void {
    void this.load(this.requestedPage);
  }

  protected async load(page = 1): Promise<void> {
    this.requestedPage = page;
    const request = ++this.listRequest;
    this.loading.set(true);
    this.listError.set('');
    let associatingLeader = true;
    try {
      // The first list must wait for the leader to be associated, even if the filter changes.
      this.leaderAssociation ??= firstValueFrom(this.api.ensureLeaderMember());
      await this.leaderAssociation;
      associatingLeader = false;
      if (request !== this.listRequest) return;
      const result = await firstValueFrom(
        this.api.list(this.query.value.trim(), page, !this.showInactive()),
      );
      if (request !== this.listRequest) return;
      this.members.set(result.items);
      this.page.set(result.page);
      this.totalPages.set(result.totalPages);
      this.totalCount.set(result.totalCount);
    } catch (e) {
      if (request === this.listRequest) {
        if (associatingLeader) this.leaderAssociation = undefined;
        this.listError.set(errorMessage(e));
      }
    } finally {
      if (request === this.listRequest) this.loading.set(false);
    }
  }

  protected select(member: TeamMember): void {
    // Switching members mid-save would let the stale response overwrite the new selection.
    if (this.memberRowLocked()) return;
    const changed = this.selected()?.id !== member.id;
    this.selected.set(member);
    this.memberPanel()?.syncFromSelection(member, changed);
  }

  protected onMemberReplaced(member: TeamMember): void {
    this.members.update((items) => items.map((m) => (m.id === member.id ? member : m)));
    this.selected.set(member);
  }

  protected onMemberRefreshed(member: TeamMember): void {
    this.members.update((items) => items.map((m) => (m.id === member.id ? member : m)));
    this.selected.update((current) => (current?.id === member.id ? member : current));
  }

  /** The "empty team" action opens the collapsed create form and lands focus on its first field. */
  protected focusCreatePanel(): void {
    this.createError.set('');
    this.showCreateForm.set(true);
    setTimeout(() => {
      const panel = this.createPanel()?.nativeElement;
      panel?.scrollIntoView?.({ block: 'start' });
      const body = panel?.querySelector<HTMLElement>('#create-employee-body');
      // Change detection may not have run yet (unit tests); the signal already asked for it open.
      if (panel) panel.hidden = false;
      if (body) body.hidden = false;
      body?.querySelector<HTMLElement>('input')?.focus({ preventScroll: true });
    });
  }

  protected toggleCreateForm(): void {
    const opening = !this.showCreateForm();
    if (opening) this.createError.set('');
    this.showCreateForm.set(opening);
  }

  /** First letter of the name for the list avatar; never empty so the circle stays balanced. */
  protected initial(name: string): string {
    return name.trim().charAt(0).toUpperCase() || '·';
  }

  /** Distinct role labels across the person's current accesses (revoked ones grant nothing). */
  protected memberRoles(member: TeamMember): string {
    const current = member.assignments.filter((a) => a.active);
    return [...new Set(current.map((a) => ESTABLISHMENT_ROLE_LABELS[a.role] ?? a.role))].join(
      ' · ',
    );
  }

  protected hasAgenda(member: TeamMember): boolean {
    return hasActiveClinicAgenda(member, this.session.user()?.clinicId);
  }

  private readonly createFieldOrder = [
    'name',
    'username',
    'email',
    'password',
    'establishmentId',
    'role',
    'transferBufferMinutes',
  ] as const;

  protected createFieldInvalid(name: (typeof this.createFieldOrder)[number]): boolean {
    const control = this.createForm.controls[name];
    return control.touched && control.invalid;
  }

  protected createFieldError(name: (typeof this.createFieldOrder)[number]): string {
    const control = this.createForm.controls[name];
    switch (name) {
      case 'name':
        return 'Indique o nome do funcionário (até 100 caracteres).';
      case 'username':
        return 'Indique o nome de acesso (até 100 caracteres).';
      case 'email':
        return 'Indique um endereço de email válido (ex.: nome@dominio.pt).';
      case 'password':
        if (control.hasError('required')) return 'Indique a palavra-passe inicial.';
        if (control.hasError('minlength') || control.hasError('maxlength')) {
          return 'A palavra-passe precisa de 15 a 512 caracteres, uma maiúscula e 3 números.';
        }
        return 'A palavra-passe precisa de uma maiúscula e pelo menos 3 números.';
      case 'establishmentId':
        return 'Escolha o gabinete inicial.';
      case 'role':
        return 'Escolha o papel inicial.';
      case 'transferBufferMinutes':
        return 'Indique um tempo de deslocação entre 0 e 180 minutos.';
    }
  }

  private focusFirstInvalidCreateField(): void {
    const firstInvalid = this.createFieldOrder.find(
      (name) => this.createForm.controls[name].invalid,
    );
    if (!firstInvalid) return;
    const panel = this.createPanel()?.nativeElement;
    const body = panel?.querySelector<HTMLElement>('#create-employee-body');
    if (panel?.hidden || body?.hidden) {
      this.showCreateForm.set(true);
      if (panel) panel.hidden = false;
      if (body) body.hidden = false;
    }
    panel
      ?.querySelector<HTMLElement>(`[formControlName="${firstInvalid}"]`)
      ?.focus({ preventScroll: false });
  }

  protected async create(): Promise<void> {
    this.createForm.markAllAsTouched();
    if (this.busy()) return;
    if (this.createForm.invalid) {
      this.focusFirstInvalidCreateField();
      return;
    }
    this.creatingMember.set(true);
    this.createError.set('');
    try {
      const value = this.createForm.getRawValue();
      const member = await firstValueFrom(this.api.create(value));
      const defaultEstablishment = this.findDefaultActiveEstablishmentId(this.establishments());
      this.createForm.reset({
        name: '',
        username: '',
        email: '',
        password: '',
        transferBufferMinutes: 0,
        establishmentId: defaultEstablishment,
        role: 'Practitioner',
      });
      this.select(member);
      await this.load();
      this.toast.show(this.createdMemberToast(value.role), { tone: 'success' });
    } catch (e) {
      this.createError.set(errorMessage(e));
      afterNextRender(() => this.createAlert()?.nativeElement.focus({ preventScroll: false }), {
        injector: this.injector,
      });
    } finally {
      this.creatingMember.set(false);
    }
  }

  private createdMemberToast(role: EstablishmentRole): string {
    if (role === 'Reception') {
      return 'Conta de receção criada com acesso ao gabinete escolhido (sem perfil de agenda).';
    }
    if (role === 'Admin') {
      return 'Conta de responsável do gabinete criada com acesso ao gabinete escolhido (sem perfil de agenda).';
    }
    return 'Conta de funcionário criada com acesso à sua agenda e ao gabinete escolhido.';
  }

  protected toggleShowInactive(): void {
    this.showInactive.update((v) => !v);
    // The server applies the filter, so the first page of the new subset is requested right away and no
    // stale member stays visible while the response is pending.
    this.members.set([]);
    void this.load();
  }

  hasUnsavedChanges(): boolean {
    if (this.createForm.dirty) return true;
    return (
      (this.establishmentsPanel()?.hasUnsavedChanges() ?? false) ||
      (this.memberPanel()?.hasUnsavedChanges() ?? false)
    );
  }

  requestLeaveConfirmation() {
    return this.departure.request();
  }
}
