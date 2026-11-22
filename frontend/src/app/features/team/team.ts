import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  signal,
} from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ActivatedRoute } from '@angular/router';
import { Auth, Session } from '../../core/auth';
import {
  AgendaProfile,
  CreatedEstablishment,
  STAFF_PERMISSIONS,
  TeamApi,
  TeamAssignment,
  TeamMember,
} from '../../core/team-api';
import { errorMessage } from '../../core/errors';
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { Dialog } from '../../shared/dialog';
import { TeamAgendaSetup } from './team-agenda-setup';

@Component({
  selector: 'gf-team',
  imports: [ReactiveFormsModule, PageHeader, TeamAgendaSetup, Dialog, UI_PRIMITIVES],
  templateUrl: './team.html',
  styleUrl: './team.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Team {
  protected readonly skeletonRows = [1, 2, 3];
  private readonly api = inject(TeamApi);
  private readonly auth = inject(Auth);
  protected readonly session = inject(Session);
  private readonly fb = inject(FormBuilder);
  protected readonly members = signal<TeamMember[]>([]);
  /** Identifies the newest list request; a slower older response never overwrites a newer filter. */
  private listRequest = 0;
  protected readonly mode =
    inject(ActivatedRoute, { optional: true })?.snapshot.data['mode'] ?? 'all';
  protected readonly establishments = signal<CreatedEstablishment[]>([]);
  protected readonly editingEstablishment = signal<CreatedEstablishment | null>(null);
  protected readonly establishmentEditForm = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    timeZone: ['Europe/Lisbon', Validators.required],
    active: [true],
  });
  protected readonly selected = signal<TeamMember | null>(null);
  protected readonly revoking = signal<{ member: TeamMember; assignment: TeamAssignment } | null>(
    null,
  );
  protected readonly revokeError = signal('');
  protected readonly loading = signal(true);
  protected readonly listError = signal('');
  private leaderAssociation: Promise<unknown> | undefined;
  private requestedPage = 1;
  protected readonly busy = signal(false);
  protected readonly creatingEstablishment = signal(false);
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly page = signal(1);
  protected readonly totalPages = signal(1);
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
    password: ['', [Validators.required, Validators.minLength(15)]],
    establishmentId: ['', Validators.required],
    transferBufferMinutes: [0, [Validators.required, Validators.min(0), Validators.max(180)]],
  });
  protected readonly editForm = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    active: [true],
    transferBufferMinutes: [0, [Validators.required, Validators.min(0), Validators.max(180)]],
  });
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
    this.assignmentForm.controls.establishmentId.valueChanges
      .pipe(takeUntilDestroyed())
      .subscribe(() => this.synchronizeAssignment());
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
        ? 'sem consultas'
        : `${profile.appointments} consulta${profile.appointments === 1 ? '' : 's'}` +
          (profile.upcomingAppointments
            ? `, ${profile.upcomingAppointments} futura${profile.upcomingAppointments === 1 ? '' : 's'}`
            : '');
    return `${profile.name} — ${history}`;
  }
  protected async loadEstablishments(): Promise<void> {
    try {
      const all = await firstValueFrom(this.api.establishments());
      const orgId = this.session.user()?.organizationId;
      const list = orgId ? all.filter((e) => e.organizationId === orgId) : all;
      this.establishments.set(list);
      if (!this.createForm.controls.establishmentId.value) {
        this.createForm.controls.establishmentId.setValue(
          list.find((e) => e.id === this.session.user()?.clinicId && e.active)?.id ??
            list.find((e) => e.active)?.id ??
            '',
        );
      }
      if (!this.assignmentForm.controls.establishmentId.value && list.length > 0) {
        this.assignmentForm.controls.establishmentId.setValue(
          this.session.user()?.clinicId ?? list[0].id,
        );
      }
    } catch (e) {
      this.error.set(errorMessage(e));
    }
  }
  protected editEstablishment(establishment: CreatedEstablishment): void {
    this.editingEstablishment.set(establishment);
    this.establishmentEditForm.reset({
      name: establishment.name,
      timeZone: establishment.timeZone,
      active: establishment.active,
    });
  }
  protected async saveEstablishment(): Promise<void> {
    const establishment = this.editingEstablishment();
    this.establishmentEditForm.markAllAsTouched();
    if (!establishment || this.busy() || this.establishmentEditForm.invalid) return;
    this.busy.set(true);
    this.error.set('');
    this.notice.set('');
    try {
      const updated = await firstValueFrom(
        this.api.updateEstablishment(establishment, this.establishmentEditForm.getRawValue()),
      );
      this.establishments.update((items) => items.map((e) => (e.id === updated.id ? updated : e)));
      this.editingEstablishment.set(null);
      if (updated.id === this.session.user()?.clinicId)
        await this.auth.selectEstablishment(updated.id);
      this.notice.set('Gabinete atualizado.');
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
  protected async createEstablishment(): Promise<void> {
    this.establishmentForm.markAllAsTouched();
    if (this.busy() || this.creatingEstablishment() || this.establishmentForm.invalid) return;
    this.creatingEstablishment.set(true);
    this.error.set('');
    this.notice.set('');
    try {
      const res = await firstValueFrom(
        this.api.createEstablishment(this.establishmentForm.getRawValue()),
      );
      this.establishmentForm.reset({ name: '', timeZone: 'Europe/Lisbon' });
      await this.loadEstablishments();
      this.notice.set(
        `Gabinete "${res.name}" criado com sucesso. Já pode atribuir funcionários a este gabinete.`,
      );
    } catch (e) {
      this.error.set(errorMessage(e));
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
    this.revoking.set(null);
    this.selected.set(member);
    this.synchronizeAssignment();
    this.editForm.reset({
      name: member.name,
      active: member.active,
      transferBufferMinutes: member.transferBufferMinutes,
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
  protected readonly permissionOptions = STAFF_PERMISSIONS;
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
  protected async togglePermission(code: string, granted: boolean): Promise<void> {
    const member = this.selected();
    if (!member || this.busy()) return;
    const next = new Set(member.permissions ?? []);
    if (granted) next.add(code);
    else next.delete(code);
    this.busy.set(true);
    this.error.set('');
    this.notice.set('');
    try {
      this.replace(await firstValueFrom(this.api.setPermissions(member, [...next].sort())));
      this.notice.set(`Permissões de ${member.name} atualizadas.`);
    } catch (e) {
      this.error.set(errorMessage(e));
      this.select(member);
    } finally {
      this.busy.set(false);
    }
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
  protected async create(): Promise<void> {
    this.createForm.markAllAsTouched();
    if (this.busy() || this.createForm.invalid) return;
    this.busy.set(true);
    this.error.set('');
    this.notice.set('');
    try {
      const member = await firstValueFrom(this.api.create(this.createForm.getRawValue()));
      this.createForm.reset({
        name: '',
        username: '',
        email: '',
        password: '',
        transferBufferMinutes: 0,
        establishmentId: this.session.user()?.clinicId ?? '',
      });
      this.select(member);
      await this.load();
      this.notice.set(
        'Conta de funcionário criada com acesso à sua agenda e ao gabinete escolhido.',
      );
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
  protected async save(): Promise<void> {
    const member = this.selected();
    this.editForm.markAllAsTouched();
    if (!member || this.busy() || this.editForm.invalid) return;
    this.busy.set(true);
    this.error.set('');
    this.notice.set('');
    try {
      this.replace(await firstValueFrom(this.api.update(member, this.editForm.getRawValue())));
      this.notice.set('Funcionário atualizado.');
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
  protected async assign(): Promise<void> {
    const member = this.selected();
    if (!member || !member.active || this.busy() || this.assignmentForm.invalid) return;
    this.busy.set(true);
    this.error.set('');
    this.notice.set('');
    try {
      const { establishmentId, role, practitionerId } = this.assignmentForm.getRawValue();
      this.replace(
        await firstValueFrom(this.api.assign(member, establishmentId, role, practitionerId)),
      );
      this.notice.set(
        practitionerId
          ? 'Perfil de agenda associado. As consultas desse perfil passam a aparecer na agenda desta pessoa.'
          : 'Acesso ao estabelecimento guardado.',
      );
      this.assignmentForm.controls.practitionerId.setValue('');
      await this.loadProfiles(establishmentId);
    } catch (e) {
      this.error.set(errorMessage(e));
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
    this.error.set('');
    this.notice.set('');
    try {
      await firstValueFrom(this.api.revoke(pending.member, pending.assignment));
      this.revoking.set(null);
      this.selected.set(null);
      await this.load();
      this.notice.set('Acesso revogado. O histórico foi conservado.');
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
  /** Temporary password of the last reset, shown once in a dialog and dropped when it closes. */
  protected readonly reset = signal<{ name: string; password: string } | null>(null);
  protected readonly resetting = signal<TeamMember | null>(null);
  protected async confirmReset(): Promise<void> {
    const member = this.resetting();
    if (!member || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      const { temporaryPassword } = await firstValueFrom(this.api.resetPassword(member.id));
      this.resetting.set(null);
      this.reset.set({ name: member.name, password: temporaryPassword });
    } catch (e) {
      this.resetting.set(null);
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
  /** Member waiting for confirmation in the app's own dialog (no blocking browser confirm). */
  protected readonly removing = signal<TeamMember | null>(null);
  protected delete(member: TeamMember): void {
    if (!this.busy()) this.removing.set(member);
  }
  protected async confirmRemoval(): Promise<void> {
    const member = this.removing();
    if (!member || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.notice.set('');
    try {
      await firstValueFrom(this.api.delete(member.id));
      this.selected.set(null);
      await this.load(this.page());
      this.removing.set(null);
      this.notice.set(`Funcionário "${member.name}" removido com sucesso.`);
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}
