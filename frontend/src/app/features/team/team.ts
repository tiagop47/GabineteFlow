import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  ElementRef,
  inject,
  Injector,
  signal,
  viewChild,
  type WritableSignal,
} from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { HttpErrorResponse } from '@angular/common/http';
import { AbstractControl, FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { debounceTime, distinctUntilChanged, firstValueFrom } from 'rxjs';
import { ActivatedRoute } from '@angular/router';
import { Auth, Session } from '../../core/auth';
import { DraftDeparture } from '../../core/pos-draft.guard';
import {
  AgendaProfile,
  CreatedEstablishment,
  EstablishmentRole,
  STAFF_PERMISSIONS,
  TeamApi,
  TeamAssignment,
  TeamMember,
} from '../../core/team-api';
import { errorMessage } from '../../core/errors';
import { PageHeader } from '../../shared/ui/page-header';
import { Pagination } from '../../shared/pagination';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { Dialog } from '../../shared/dialog';
import { StaffPinSection } from '../../shared/staff-pin-section';
import { UnsavedLeaveDialog } from '../../shared/unsaved-leave-dialog';
import { TeamAgendaSetup } from './team-agenda-setup';
import { ToastService } from '../../shared/ui/toast';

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

/** 412 means the record changed since it was loaded: reload the fresh copy before offering retry. */
const isConflict = (e: unknown) => e instanceof HttpErrorResponse && e.status === 412;

@Component({
  selector: 'gf-team',
  imports: [
    ReactiveFormsModule,
    PageHeader,
    Pagination,
    TeamAgendaSetup,
    Dialog,
    StaffPinSection,
    UnsavedLeaveDialog,
    UI_PRIMITIVES,
  ],
  templateUrl: './team.html',
  styleUrl: './team.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Team {
  protected readonly skeletonRows = [1, 2, 3];
  protected readonly timeZoneLabels: Readonly<Record<string, string>> = {
    'Europe/Lisbon': 'Portugal Continental',
    'Atlantic/Madeira': 'Madeira',
    'Atlantic/Azores': 'Açores',
  };
  private readonly api = inject(TeamApi);
  private readonly auth = inject(Auth);
  protected readonly session = inject(Session);
  private readonly fb = inject(FormBuilder);
  private readonly injector = inject(Injector);
  private readonly toast = inject(ToastService);
  protected readonly departure = new DraftDeparture();
  private readonly signingPin = viewChild(StaffPinSection);
  private readonly agendaSetup = viewChild(TeamAgendaSetup);
  protected readonly members = signal<TeamMember[]>([]);
  /** Identifies the newest list request; a slower older response never overwrites a newer filter. */
  private listRequest = 0;
  protected readonly mode =
    inject(ActivatedRoute, { optional: true })?.snapshot.data['mode'] ?? 'all';
  protected readonly establishments = signal<CreatedEstablishment[]>([]);
  protected readonly establishmentsError = signal('');
  protected readonly establishmentsLoading = signal(false);
  /** Identifies the newest establishments request; a slower older response never wins. */
  private establishmentsRequest = 0;
  /** Establishment waiting for confirmation before its access is suspended. */
  protected readonly suspending = signal<CreatedEstablishment | null>(null);
  protected readonly suspensionError = signal('');
  /** Member waiting for confirmation before the account is deactivated. */
  protected readonly deactivating = signal<TeamMember | null>(null);
  protected readonly deactivationError = signal('');
  protected readonly editingEstablishment = signal<CreatedEstablishment | null>(null);
  protected readonly showEstablishmentForm = signal(false);
  protected readonly establishmentEditForm = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    timeZone: ['Europe/Lisbon', Validators.required],
    active: [true],
  });
  protected readonly memberDetails = viewChild<ElementRef<HTMLElement>>('memberDetails');
  protected readonly createPanel = viewChild<ElementRef<HTMLElement>>('createPanel');
  protected readonly createAlert = viewChild('createAlert', {
    read: ElementRef<HTMLElement>,
  });
  /** The create form stays mounted while collapsed so an unsent draft is never lost. */
  protected readonly showCreateForm = signal(false);
  protected readonly establishmentEdit =
    viewChild<ElementRef<HTMLFormElement>>('establishmentEdit');
  protected readonly selected = signal<TeamMember | null>(null);
  protected readonly revoking = signal<{ member: TeamMember; assignment: TeamAssignment } | null>(
    null,
  );
  protected readonly revokeError = signal('');
  protected readonly resetError = signal('');
  protected readonly removalError = signal('');
  protected readonly loading = signal(true);
  protected readonly listError = signal('');
  private leaderAssociation: Promise<unknown> | undefined;
  private requestedPage = 1;
  protected readonly busy = signal(false);
  protected readonly createError = signal('');
  protected readonly creatingEstablishment = signal(false);
  protected readonly page = signal(1);
  protected readonly totalPages = signal(1);
  protected readonly totalCount = signal(0);
  protected readonly showInactive = signal(false);
  protected readonly query = this.fb.nonNullable.control('');
  protected readonly establishmentForm = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    timeZone: ['Europe/Lisbon', [Validators.required]],
  });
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
  protected readonly editForm = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    active: [true],
    transferBufferMinutes: [0, [Validators.required, Validators.min(0), Validators.max(180)]],
  });
  protected readonly createProfileOption = 'create-new';
  protected readonly assignmentForm = this.fb.nonNullable.group({
    establishmentId: ['', Validators.required],
    role: ['Practitioner', Validators.required],
    // '' keeps the person's current agenda profile in that workspace, or creates one.
    practitionerId: [''],
  });
  /** Agenda profiles of the workspace chosen in the assignment form. */
  protected readonly profiles = signal<AgendaProfile[]>([]);
  private profileRequest = 0;
  private readonly establishmentChoice = toSignal(
    this.assignmentForm.controls.establishmentId.valueChanges,
    { initialValue: '' },
  );
  protected readonly roleChoice = toSignal(this.assignmentForm.controls.role.valueChanges, {
    initialValue: 'Practitioner',
  });
  /** Profiles this person may take: nobody's yet, active. Old ones keep their appointments. */
  protected readonly availableProfiles = computed(() =>
    this.profiles().filter((p) => p.active && !p.staffMemberId),
  );
  protected readonly currentProfile = computed(() => {
    const member = this.selected();
    return this.profiles().find((p) => !!member && p.staffMemberId === member.id) ?? null;
  });
  protected readonly roles: Record<string, string> = {
    Admin: 'Responsável do gabinete',
    Reception: 'Receção',
    Practitioner: 'Funcionário',
  };
  constructor() {
    if (this.mode !== 'establishments') void this.load();
    void this.loadEstablishments();
    // Filter as the name is typed, like Clientes; load() drops answers to older queries.
    this.query.valueChanges
      .pipe(debounceTime(300), distinctUntilChanged(), takeUntilDestroyed())
      .subscribe(() => void this.load());
    this.assignmentForm.controls.establishmentId.valueChanges
      .pipe(takeUntilDestroyed())
      .subscribe(() => this.synchronizeAssignment());
    this.createForm.valueChanges.pipe(takeUntilDestroyed()).subscribe(() => {
      if (this.createError()) this.createError.set('');
    });
    effect(() => {
      const establishment = this.establishmentChoice();
      if (this.mode !== 'establishments') void this.loadProfiles(establishment);
    });
  }
  private async loadProfiles(establishmentId: string): Promise<void> {
    const request = ++this.profileRequest;
    this.profiles.set([]);
    if (!establishmentId) return;
    try {
      const profiles = await firstValueFrom(this.api.agendaProfiles(establishmentId));
      if (request === this.profileRequest) this.profiles.set(profiles);
    } catch {
      // Listing is a convenience of the leader; without it the assignment keeps the current profile.
      if (request === this.profileRequest) this.profiles.set([]);
    }
  }
  protected profileLabel(profile: AgendaProfile): string {
    const history =
      profile.appointments === 0
        ? 'sem marcações'
        : `${profile.appointments} marcaç${profile.appointments === 1 ? 'ão' : 'ões'}` +
          (profile.upcomingAppointments
            ? `, ${profile.upcomingAppointments} futura${profile.upcomingAppointments === 1 ? '' : 's'}`
            : '');
    return `${profile.name} — ${history}`;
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
  private defaultActiveEstablishmentId(list: CreatedEstablishment[]): string {
    const clinicId = this.session.user()?.clinicId;
    const active = list.filter((e) => e.active);
    return (active.find((e) => e.id === clinicId) ?? active[0])?.id ?? '';
  }
  /** The API rejects suspended workspaces (404), so the forms must never keep one selected. */
  private selectDefaultEstablishments(list: CreatedEstablishment[]): void {
    const isActive = (id: string) => list.some((e) => e.id === id && e.active);
    const fallback = this.defaultActiveEstablishmentId(list);
    for (const control of [
      this.createForm.controls.establishmentId,
      this.assignmentForm.controls.establishmentId,
    ]) {
      if (!isActive(control.value)) control.setValue(fallback);
    }
  }
  protected retryEstablishments(): void {
    if (this.establishmentsLoading()) return;
    void this.loadEstablishments();
  }

  protected editEstablishment(establishment: CreatedEstablishment): void {
    this.editingEstablishment.set(establishment);
    this.establishmentEditForm.reset({
      name: establishment.name,
      timeZone: establishment.timeZone,
      active: establishment.active,
    });
    this.focusEstablishmentEdit();
  }
  protected async saveEstablishment(): Promise<void> {
    const establishment = this.editingEstablishment();
    this.establishmentEditForm.markAllAsTouched();
    if (!establishment || this.busy() || this.establishmentEditForm.invalid) return;
    // Suspending blocks access to the workspace: it always needs an explicit confirmation.
    if (establishment.active && !this.establishmentEditForm.controls.active.value) {
      this.suspensionError.set('');
      this.suspending.set(establishment);
      return;
    }
    await this.persistEstablishment(establishment);
  }
  protected async confirmSuspension(): Promise<void> {
    const establishment = this.suspending();
    if (!establishment || this.busy()) return;
    // The dialog stays open until the request resolves: a failure keeps target and draft visible.
    if (await this.persistEstablishment(establishment, this.suspensionError)) {
      this.suspending.set(null);
    }
  }
  private async persistEstablishment(
    establishment: CreatedEstablishment,
    inlineError?: WritableSignal<string>,
  ): Promise<boolean> {
    this.busy.set(true);
    inlineError?.set('');
    try {
      const updated = await firstValueFrom(
        this.api.updateEstablishment(establishment, this.establishmentEditForm.getRawValue()),
      );
      this.establishments.update((items) => items.map((e) => (e.id === updated.id ? updated : e)));
      this.selectDefaultEstablishments(this.establishments());
      this.editingEstablishment.set(null);
      this.toast.show('Gabinete atualizado.', { tone: 'success' });
      if (updated.id === this.session.user()?.clinicId)
        await this.refreshSavedEstablishment(updated.id);
      return true;
    } catch (e) {
      if (isConflict(e)) await this.reloadEstablishment(establishment);
      const message = errorMessage(e);
      if (inlineError) inlineError.set(message);
      else this.toast.show(message, { tone: 'danger' });
      return false;
    } finally {
      this.busy.set(false);
    }
  }
  private async refreshSavedEstablishment(id: string): Promise<void> {
    try {
      await this.auth.selectEstablishment(id);
    } catch {
      this.toast.show(
        'Não foi possível atualizar a sessão. Atualize a página para ver os dados do gabinete no cabeçalho.',
        { tone: 'warning' },
      );
    }
  }
  /** Reloads the list after a 412 and refreshes the open editors without touching the draft. */
  private async reloadEstablishment(establishment: CreatedEstablishment): Promise<void> {
    await this.loadEstablishments();
    const fresh = this.establishments().find((e) => e.id === establishment.id);
    if (!fresh) return;
    this.editingEstablishment.update((current) => (current?.id === fresh.id ? fresh : current));
    this.suspending.update((current) => (current?.id === fresh.id ? fresh : current));
  }
  protected async createEstablishment(): Promise<void> {
    this.establishmentForm.markAllAsTouched();
    if (this.busy() || this.creatingEstablishment() || this.establishmentForm.invalid) return;
    this.creatingEstablishment.set(true);
    try {
      const res = await firstValueFrom(
        this.api.createEstablishment(this.establishmentForm.getRawValue()),
      );
      this.establishmentForm.reset({ name: '', timeZone: 'Europe/Lisbon' });
      await this.loadEstablishments();
      this.toast.show(
        `Gabinete "${res.name}" criado com sucesso. Já pode atribuir funcionários a este gabinete.`,
        { tone: 'success' },
      );
    } catch (e) {
      this.toast.show(errorMessage(e), { tone: 'danger' });
    } finally {
      this.creatingEstablishment.set(false);
    }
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
    this.permissionError.set('');
    const changed = this.selected()?.id !== member.id;
    this.revoking.set(null);
    this.selected.set(member);
    this.synchronizeAssignment();
    this.editForm.reset({
      name: member.name,
      active: member.active,
      transferBufferMinutes: member.transferBufferMinutes,
    });
    if (changed) {
      this.assignmentForm.markAsPristine();
      this.focusMemberDetail();
    }
  }
  /** Scrolls the detail panel into view and lands focus on its heading (mobile-first). */
  private focusMemberDetail(): void {
    setTimeout(() => {
      const section = this.memberDetails()?.nativeElement;
      section?.scrollIntoView?.({ block: 'start' });
      section?.querySelector<HTMLElement>('h2')?.focus({ preventScroll: true });
    });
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
  private focusEstablishmentEdit(): void {
    setTimeout(() => {
      const form = this.establishmentEdit()?.nativeElement;
      form?.scrollIntoView?.({ block: 'start' });
      form?.querySelector<HTMLElement>('input')?.focus({ preventScroll: true });
    });
  }
  private synchronizeAssignment(): void {
    const establishmentId = this.assignmentForm.controls.establishmentId.value;
    const assignment = this.selected()?.assignments.find(
      (item) => item.establishmentId === establishmentId,
    );
    this.assignmentForm.patchValue({
      role: assignment?.role ?? 'Practitioner',
      practitionerId: '',
    });
  }
  protected readonly permissionError = signal('');
  protected readonly permissionOptions = STAFF_PERMISSIONS;
  protected readonly canManageTeam = computed(
    () =>
      this.session.user()?.organizationRole === 'Leader' &&
      (this.session.user()?.capabilities?.includes('Team.Manage') ?? false),
  );
  protected isLeaderSelf(member: TeamMember): boolean {
    return (
      member.userId === this.session.user()?.id &&
      this.session.user()?.organizationRole === 'Leader'
    );
  }
  protected hasPermission(member: TeamMember, code: string): boolean {
    return (member.permissions ?? []).includes(code);
  }
  /** Saves at once: the employee gains or loses the access on their next request. */
  protected async togglePermission(code: string, box: HTMLInputElement): Promise<void> {
    const member = this.selected();
    if (!member || this.busy()) return;
    const next = new Set(member.permissions ?? []);
    if (box.checked) next.add(code);
    else next.delete(code);
    this.permissionError.set('');
    this.busy.set(true);
    try {
      const updated = await firstValueFrom(this.api.setPermissions(member, [...next].sort()));
      this.members.update((items) =>
        items.map((item) => (item.id === updated.id ? updated : item)),
      );
      if (this.selected()?.id === updated.id) this.selected.set(updated);
      this.toast.show(`Permissões de ${member.name} atualizadas.`, { tone: 'success' });
    } catch (error) {
      box.checked = this.hasPermission(member, code);
      if (this.selected()?.id === member.id) {
        this.permissionError.set(`Não foi possível guardar a permissão. ${errorMessage(error)}`);
      }
    } finally {
      this.busy.set(false);
    }
  }
  /** Distinct role labels across the person's current accesses (revoked ones grant nothing). */
  protected memberRoles(member: TeamMember): string {
    const current = member.assignments.filter((a) => a.active);
    return [...new Set(current.map((a) => this.roles[a.role] ?? a.role))].join(' · ');
  }
  protected hasAgenda(member: TeamMember): boolean {
    return (
      member.active &&
      member.assignments.some(
        (assignment) =>
          assignment.establishmentId === this.session.user()?.clinicId &&
          assignment.active &&
          !!assignment.practitionerId,
      )
    );
  }
  private replace(member: TeamMember): void {
    this.members.update((items) => items.map((m) => (m.id === member.id ? member : m)));
    this.select(member);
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
    this.busy.set(true);
    this.createError.set('');
    try {
      const value = this.createForm.getRawValue();
      const member = await firstValueFrom(this.api.create(value));
      const defaultEstablishment = this.defaultActiveEstablishmentId(this.establishments());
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
      this.busy.set(false);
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
  protected async save(): Promise<void> {
    const member = this.selected();
    this.editForm.markAllAsTouched();
    if (!member || this.busy() || this.editForm.invalid) return;
    // Deactivating the account blocks sign-in: it always needs an explicit confirmation.
    if (member.active && !this.editForm.controls.active.value) {
      this.deactivationError.set('');
      this.deactivating.set(member);
      return;
    }
    await this.persistMember(member);
  }
  protected async confirmDeactivation(): Promise<void> {
    const member = this.deactivating();
    if (!member || this.busy()) return;
    // The dialog stays open until the request resolves: a failure keeps target and draft visible.
    if (await this.persistMember(member, this.deactivationError)) {
      this.deactivating.set(null);
    }
  }
  private async persistMember(
    member: TeamMember,
    inlineError?: WritableSignal<string>,
  ): Promise<boolean> {
    this.busy.set(true);
    inlineError?.set('');
    try {
      this.replace(await firstValueFrom(this.api.update(member, this.editForm.getRawValue())));
      await this.loadProfiles(this.assignmentForm.controls.establishmentId.value);
      this.toast.show('Funcionário atualizado.', { tone: 'success' });
      return true;
    } catch (e) {
      if (isConflict(e)) await this.reloadMember(member);
      const message = errorMessage(e);
      if (inlineError) inlineError.set(message);
      else this.toast.show(message, { tone: 'danger' });
      return false;
    } finally {
      this.busy.set(false);
    }
  }
  /** Reloads the list after a 412 and refreshes the open editors without touching the draft. */
  private async reloadMember(member: TeamMember): Promise<void> {
    await this.load(this.page());
    const fresh = this.members().find((m) => m.id === member.id);
    if (!fresh) return;
    this.selected.update((current) => (current?.id === fresh.id ? fresh : current));
    this.deactivating.update((current) => (current?.id === fresh.id ? fresh : current));
  }
  protected async assign(): Promise<void> {
    const member = this.selected();
    if (!member || !member.active || this.busy() || this.assignmentForm.invalid) return;
    this.busy.set(true);
    try {
      const { establishmentId, role, practitionerId } = this.assignmentForm.getRawValue();
      const createNewProfile =
        role === 'Practitioner' && practitionerId === this.createProfileOption;
      const profileId = role === 'Practitioner' && !createNewProfile ? practitionerId : '';
      this.replace(
        await firstValueFrom(
          this.api.assign(
            member,
            establishmentId,
            role,
            createNewProfile ? null : profileId,
            createNewProfile,
          ),
        ),
      );
      this.toast.show(
        createNewProfile
          ? 'Perfil de agenda criado.'
          : profileId
            ? 'Perfil de agenda associado. As marcações desse perfil passam a aparecer na agenda desta pessoa.'
            : 'Acesso ao estabelecimento guardado.',
        { tone: 'success' },
      );
      this.assignmentForm.controls.practitionerId.setValue('');
      this.assignmentForm.markAsPristine();
      await this.loadProfiles(establishmentId);
    } catch (e) {
      this.toast.show(errorMessage(e), { tone: 'danger' });
    } finally {
      this.busy.set(false);
    }
  }
  protected revoke(assignment: TeamAssignment): void {
    const member = this.selected();
    if (!member || !assignment.active || this.busy()) return;
    this.revokeError.set('');
    this.revoking.set({ member, assignment });
  }
  protected async confirmRevoke(): Promise<void> {
    const pending = this.revoking();
    if (!pending || this.busy()) return;
    this.busy.set(true);
    this.revokeError.set('');
    try {
      await firstValueFrom(this.api.revoke(pending.member, pending.assignment));
      this.revoking.set(null);
      this.selected.set(null);
      await this.load();
      this.toast.show('Acesso revogado. O histórico foi conservado.', { tone: 'success' });
    } catch (e) {
      this.revokeError.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
  protected toggleShowInactive(): void {
    this.showInactive.update((v) => !v);
    // The server applies the filter, so the first page of the new subset is requested right away and no
    // stale member stays visible while the response is pending.
    this.members.set([]);
    void this.load();
  }

  hasUnsavedChanges(): boolean {
    if (this.createForm.dirty || this.establishmentForm.dirty) return true;
    if (this.editingEstablishment() && this.establishmentEditForm.dirty) return true;
    if (this.selected() && (this.editForm.dirty || this.assignmentForm.dirty)) return true;
    return (
      (this.signingPin()?.hasUnsavedChanges() ?? false) ||
      (this.agendaSetup()?.hasUnsavedChanges() ?? false)
    );
  }

  requestLeaveConfirmation() {
    return this.departure.request();
  }
  /** Temporary password of the last reset, shown once in a dialog and dropped when it closes. */
  protected readonly reset = signal<{ name: string; password: string } | null>(null);
  protected readonly resetting = signal<TeamMember | null>(null);
  /** Each new target starts with a clean dialog: an old failure never leaks into another person. */
  protected askReset(member: TeamMember): void {
    if (this.busy()) return;
    this.resetError.set('');
    this.resetting.set(member);
  }
  protected async confirmReset(): Promise<void> {
    const member = this.resetting();
    if (!member || this.busy()) return;
    this.busy.set(true);
    this.resetError.set('');
    try {
      const { temporaryPassword } = await firstValueFrom(this.api.resetPassword(member.id));
      this.resetting.set(null);
      this.reset.set({ name: member.name, password: temporaryPassword });
    } catch (e) {
      // The dialog stays open with the failure inline: nothing was reset, nothing is hidden.
      this.resetError.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
  /** Member waiting for confirmation in the app's own dialog (no blocking browser confirm). */
  protected readonly removing = signal<TeamMember | null>(null);
  protected delete(member: TeamMember): void {
    if (this.busy()) return;
    this.removalError.set('');
    this.removing.set(member);
  }
  protected async confirmRemoval(): Promise<void> {
    const member = this.removing();
    if (!member || this.busy()) return;
    this.busy.set(true);
    this.removalError.set('');
    try {
      await firstValueFrom(this.api.delete(member.id));
      this.selected.set(null);
      await this.load(this.page());
      this.removing.set(null);
      this.toast.show(`Funcionário "${member.name}" removido com sucesso.`, { tone: 'success' });
    } catch (e) {
      // The dialog stays open with the failure inline so the leader can retry or cancel.
      this.removalError.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}
