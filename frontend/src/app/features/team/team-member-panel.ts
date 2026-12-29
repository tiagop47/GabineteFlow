import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
  inject,
  input,
  output,
  signal,
  viewChild,
  type WritableSignal,
} from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { HttpErrorResponse } from '@angular/common/http';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import { countLabel } from '../../core/format';
import {
  AgendaProfile,
  CreatedEstablishment,
  STAFF_PERMISSIONS,
  TeamApi,
  TeamAssignment,
  TeamMember,
} from '../../core/team-api';
import { Dialog } from '../../shared/dialog';
import { StaffPinSection } from '../../domain/staff-pin-section';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { ToastService } from '../../shared/ui/toast';
import { TeamAgendaSetup } from './team-agenda-setup';

/** 412 means the record changed since it was loaded: reload the fresh copy before offering retry. */
const isConflict = (e: unknown) => e instanceof HttpErrorResponse && e.status === 412;

export const ESTABLISHMENT_ROLE_LABELS: Readonly<Record<string, string>> = {
  Admin: 'Responsável do gabinete',
  Reception: 'Receção',
  Practitioner: 'Funcionário',
};

export function hasActiveClinicAgenda(member: TeamMember, clinicId: string | undefined): boolean {
  return (
    member.active &&
    member.assignments.some(
      (assignment) =>
        assignment.establishmentId === clinicId && assignment.active && !!assignment.practitionerId,
    )
  );
}

/** Selected member detail panel: profile edit, establishment accesses, PIN, permissions and danger dialogs. */
@Component({
  selector: 'gf-team-member-panel',
  imports: [ReactiveFormsModule, TeamAgendaSetup, Dialog, StaffPinSection, UI_PRIMITIVES],
  templateUrl: './team-member-panel.html',
  styleUrl: './team-member-panel.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class TeamMemberPanel {
  readonly member = input<TeamMember | null>(null);
  readonly mode = input.required<string>();
  readonly establishments = input.required<readonly CreatedEstablishment[]>();
  readonly establishmentsError = input.required<string>();
  readonly establishmentsLoading = input.required<boolean>();
  readonly defaultEstablishmentId = input.required<string>();
  readonly externalBusy = input(false);
  readonly reloadMembers = input.required<(keepPage?: boolean) => Promise<TeamMember[]>>();

  readonly retryEstablishments = output<void>();
  readonly memberReplaced = output<TeamMember>();
  readonly memberRefreshed = output<TeamMember>();
  readonly selectionCleared = output<void>();

  private readonly api = inject(TeamApi);
  protected readonly session = inject(Session);
  private readonly fb = inject(FormBuilder);
  private readonly toast = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);

  private readonly signingPin = viewChild(StaffPinSection);
  private readonly agendaSetup = viewChild(TeamAgendaSetup);
  protected readonly memberDetails = viewChild<ElementRef<HTMLElement>>('memberDetails');

  readonly working = signal(false);
  protected readonly busy = computed(() => this.externalBusy() || this.working());
  protected readonly roles = ESTABLISHMENT_ROLE_LABELS;
  protected readonly permissionOptions = STAFF_PERMISSIONS;
  protected readonly createProfileOption = 'create-new';

  protected readonly permissionError = signal('');
  protected readonly revoking = signal<{ member: TeamMember; assignment: TeamAssignment } | null>(
    null,
  );
  protected readonly revokeError = signal('');
  /** Member waiting for confirmation before the account is deactivated. */
  protected readonly deactivating = signal<TeamMember | null>(null);
  protected readonly deactivationError = signal('');
  /** Temporary password of the last reset, shown once in a dialog and dropped when it closes. */
  protected readonly reset = signal<{ name: string; password: string } | null>(null);
  protected readonly resetting = signal<TeamMember | null>(null);
  protected readonly resetError = signal('');
  /** Member waiting for confirmation in the app's own dialog (no blocking browser confirm). */
  protected readonly removing = signal<TeamMember | null>(null);
  protected readonly removalError = signal('');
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
  private profilesLoadSeq = 0;
  private lastMemberId: string | null = null;
  private mutationSeq = 0;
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
    const member = this.member();
    return this.profiles().find((p) => !!member && p.staffMemberId === member.id) ?? null;
  });
  protected readonly canManageTeam = computed(
    () =>
      this.session.user()?.organizationRole === 'Leader' &&
      (this.session.user()?.capabilities?.includes('Team.Manage') ?? false),
  );

  constructor() {
    this.assignmentForm.controls.establishmentId.valueChanges
      .pipe(takeUntilDestroyed())
      .subscribe(() => this.synchronizeAssignment());
    effect(() => {
      void this.loadProfiles(this.establishmentChoice());
    });
    // Keep the assignment select off suspended workspaces as soon as establishments arrive or change.
    effect(() => {
      this.syncDefaultEstablishment(this.establishments(), this.defaultEstablishmentId());
    });
    // Reset forms only when switching to a different member; same-ID refreshes preserve in-progress drafts.
    effect(() => {
      const current = this.member();
      if (!current) {
        this.lastMemberId = null;
        this.revoking.set(null);
        this.permissionError.set('');
        return;
      }
      if (current.id !== this.lastMemberId) this.syncFromSelection(current, true);
    });
    // A context switch invalidates every pending confirmation and drops any shown temporary password.
    let firstEpochRun = true;
    effect(() => {
      this.session.contextEpoch();
      if (firstEpochRun) {
        firstEpochRun = false;
        return;
      }
      this.revoking.set(null);
      this.resetting.set(null);
      this.removing.set(null);
      this.deactivating.set(null);
      this.reset.set(null);
    });
  }

  /** Synchronizes the form when the parent selects a member (including re-clicking the same row). */
  syncFromSelection(member: TeamMember, changed: boolean): void {
    this.lastMemberId = member.id;
    this.permissionError.set('');
    this.revoking.set(null);
    this.synchronizeAssignment(member);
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

  /** The API rejects suspended workspaces (404), so the form must never keep one selected. */
  syncDefaultEstablishment(list: readonly CreatedEstablishment[], fallback: string): void {
    const current = this.assignmentForm.controls.establishmentId.value;
    if (!list.some((e) => e.id === current && e.active)) {
      this.assignmentForm.controls.establishmentId.setValue(fallback);
    }
  }

  hasUnsavedChanges(): boolean {
    if (this.member() && (this.editForm.dirty || this.assignmentForm.dirty)) return true;
    return (
      (this.signingPin()?.hasUnsavedChanges() ?? false) ||
      (this.agendaSetup()?.hasUnsavedChanges() ?? false)
    );
  }

  /** Scrolls the detail panel into view and lands focus on its heading (mobile-first). */
  private focusMemberDetail(): void {
    setTimeout(() => {
      const section = this.memberDetails()?.nativeElement;
      section?.scrollIntoView?.({ block: 'start' });
      section?.querySelector<HTMLElement>('h2')?.focus({ preventScroll: true });
    });
  }

  private synchronizeAssignment(target = this.member()): void {
    const establishmentId = this.assignmentForm.controls.establishmentId.value;
    const assignment = target?.assignments.find((item) => item.establishmentId === establishmentId);
    this.assignmentForm.patchValue({
      role: assignment?.role ?? 'Practitioner',
      practitionerId: '',
    });
  }

  /** A completion is stale once the panel was destroyed, another member is shown or the clinic changed. */
  private isActiveTarget(memberId: string, epoch: number): boolean {
    return (
      !this.destroyRef.destroyed &&
      this.member()?.id === memberId &&
      this.session.contextEpoch() === epoch
    );
  }

  private async loadProfiles(establishmentId: string): Promise<void> {
    const request = ++this.profilesLoadSeq;
    const epoch = this.session.contextEpoch();
    const isCurrent = () =>
      request === this.profilesLoadSeq &&
      !this.destroyRef.destroyed &&
      this.session.contextEpoch() === epoch;
    this.profiles.set([]);
    if (!establishmentId) return;
    try {
      const profiles = await firstValueFrom(this.api.agendaProfiles(establishmentId));
      if (isCurrent()) this.profiles.set(profiles);
    } catch {
      // Listing is a convenience of the leader; without it the assignment keeps the current profile.
      if (isCurrent()) this.profiles.set([]);
    }
  }

  protected profileLabel(profile: AgendaProfile): string {
    const appointments =
      profile.appointments === 0
        ? 'sem marcações'
        : countLabel(profile.appointments, 'marcação', 'marcações');
    const upcoming = profile.upcomingAppointments
      ? `, ${countLabel(profile.upcomingAppointments, 'futura', 'futuras')}`
      : '';
    return `${profile.name} — ${appointments}${upcoming}`;
  }

  protected isLeaderSelf(member: TeamMember): boolean {
    return (
      member.userId === this.session.user()?.id &&
      this.session.user()?.organizationRole === 'Leader'
    );
  }
  protected hasAgenda(member: TeamMember): boolean {
    return hasActiveClinicAgenda(member, this.session.user()?.clinicId);
  }
  protected hasPermission(member: TeamMember, code: string): boolean {
    return (member.permissions ?? []).includes(code);
  }
  protected onAgendaChanged(updated: TeamMember): void {
    // A late answer from the previous member's agenda setup must not replace the current one.
    if (this.member()?.id !== updated.id) return;
    this.syncFromSelection(updated, false);
    this.memberReplaced.emit(updated);
    void this.reloadMembers()(true);
  }

  /** Saves at once: the employee gains or loses the access on their next request. */
  protected async togglePermission(code: string, box: HTMLInputElement): Promise<void> {
    const member = this.member();
    const epoch = this.session.contextEpoch();
    if (!member || this.busy()) return;
    const seq = ++this.mutationSeq;
    const next = new Set(member.permissions ?? []);
    if (box.checked) next.add(code);
    else next.delete(code);
    this.permissionError.set('');
    this.working.set(true);
    try {
      const updated = await firstValueFrom(this.api.setPermissions(member, [...next].sort()));
      if (!this.isActiveTarget(member.id, epoch)) return;
      this.memberRefreshed.emit(updated);
      this.toast.show(`Permissões de ${member.name} atualizadas.`, { tone: 'success' });
    } catch (error) {
      if (!this.isActiveTarget(member.id, epoch)) return;
      box.checked = this.hasPermission(member, code);
      this.permissionError.set(`Não foi possível guardar a permissão. ${errorMessage(error)}`);
    } finally {
      if (!this.destroyRef.destroyed && seq === this.mutationSeq) this.working.set(false);
    }
  }

  protected async save(): Promise<void> {
    const member = this.member();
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
    const epoch = this.session.contextEpoch();
    const seq = ++this.mutationSeq;
    this.working.set(true);
    inlineError?.set('');
    try {
      const updated = await firstValueFrom(this.api.update(member, this.editForm.getRawValue()));
      // A stale success still closes the confirmation: the write did happen server-side.
      if (!this.isActiveTarget(member.id, epoch)) return true;
      this.syncFromSelection(updated, false);
      this.memberReplaced.emit(updated);
      await this.loadProfiles(this.assignmentForm.controls.establishmentId.value);
      if (!this.isActiveTarget(member.id, epoch)) return true;
      this.toast.show('Funcionário atualizado.', { tone: 'success' });
      return true;
    } catch (e) {
      if (!this.isActiveTarget(member.id, epoch)) return false;
      if (isConflict(e)) {
        await this.reloadMember(member);
        if (!this.isActiveTarget(member.id, epoch)) return false;
      }
      const message = errorMessage(e);
      if (inlineError) inlineError.set(message);
      else this.toast.show(message, { tone: 'danger' });
      return false;
    } finally {
      if (!this.destroyRef.destroyed && seq === this.mutationSeq) this.working.set(false);
    }
  }

  /** Reloads the list after a 412 and refreshes the open editors without touching the draft. */
  private async reloadMember(member: TeamMember): Promise<void> {
    const list = await this.reloadMembers()(true);
    const fresh = list.find((m) => m.id === member.id);
    if (!fresh) return;
    this.memberRefreshed.emit(fresh);
    this.deactivating.update((current) => (current?.id === fresh.id ? fresh : current));
  }

  protected async assign(): Promise<void> {
    const member = this.member();
    const epoch = this.session.contextEpoch();
    if (!member || !member.active || this.busy() || this.assignmentForm.invalid) return;
    const seq = ++this.mutationSeq;
    this.working.set(true);
    try {
      const { establishmentId, role, practitionerId } = this.assignmentForm.getRawValue();
      const createNewProfile =
        role === 'Practitioner' && practitionerId === this.createProfileOption;
      const profileId = role === 'Practitioner' && !createNewProfile ? practitionerId : '';
      const updated = await firstValueFrom(
        this.api.assign(
          member,
          establishmentId,
          role,
          createNewProfile ? null : profileId,
          createNewProfile,
        ),
      );
      if (!this.isActiveTarget(member.id, epoch)) return;
      this.syncFromSelection(updated, false);
      this.memberReplaced.emit(updated);
      this.toast.show(this.assignToast(createNewProfile, profileId), { tone: 'success' });
      this.assignmentForm.controls.practitionerId.setValue('');
      this.assignmentForm.markAsPristine();
      await this.loadProfiles(establishmentId);
    } catch (e) {
      if (this.isActiveTarget(member.id, epoch)) {
        this.toast.show(errorMessage(e), { tone: 'danger' });
      }
    } finally {
      if (!this.destroyRef.destroyed && seq === this.mutationSeq) this.working.set(false);
    }
  }

  private assignToast(createNewProfile: boolean, profileId: string): string {
    if (createNewProfile) return 'Perfil de agenda criado.';
    if (profileId) {
      return 'Perfil de agenda associado. As marcações desse perfil passam a aparecer na agenda desta pessoa.';
    }
    return 'Acesso ao estabelecimento guardado.';
  }

  protected revoke(assignment: TeamAssignment): void {
    const member = this.member();
    if (!member || !assignment.active || this.busy()) return;
    this.revokeError.set('');
    this.revoking.set({ member, assignment });
  }

  protected async confirmRevoke(): Promise<void> {
    const pending = this.revoking();
    const epoch = this.session.contextEpoch();
    if (!pending || this.busy()) return;
    const seq = ++this.mutationSeq;
    this.working.set(true);
    this.revokeError.set('');
    try {
      await firstValueFrom(this.api.revoke(pending.member, pending.assignment));
      // Snapshot before emitting: clearing the selection makes the target inactive.
      const active = this.isActiveTarget(pending.member.id, epoch);
      // A stale success still closes the confirmation: the write did happen server-side.
      if (!this.destroyRef.destroyed) this.revoking.set(null);
      if (active) {
        this.selectionCleared.emit();
        await this.reloadMembers()(false);
        if (!this.destroyRef.destroyed && this.session.contextEpoch() === epoch) {
          this.toast.show('Acesso revogado. O histórico foi conservado.', { tone: 'success' });
        }
      }
    } catch (e) {
      if (this.isActiveTarget(pending.member.id, epoch)) {
        this.revokeError.set(errorMessage(e));
      }
    } finally {
      if (!this.destroyRef.destroyed && seq === this.mutationSeq) this.working.set(false);
    }
  }

  /** Each new target starts with a clean dialog: an old failure never leaks into another person. */
  protected askReset(member: TeamMember): void {
    if (this.busy()) return;
    this.resetError.set('');
    this.resetting.set(member);
  }

  protected async confirmReset(): Promise<void> {
    const member = this.resetting();
    const epoch = this.session.contextEpoch();
    if (!member || this.busy()) return;
    const seq = ++this.mutationSeq;
    this.working.set(true);
    this.resetError.set('');
    try {
      const { temporaryPassword } = await firstValueFrom(this.api.resetPassword(member.id));
      // The temporary password is shown once: it is delivered even if the selection moved on,
      // but never after the context changed or the panel was destroyed.
      if (!this.destroyRef.destroyed) {
        this.resetting.set(null);
        if (this.session.contextEpoch() === epoch) {
          this.reset.set({ name: member.name, password: temporaryPassword });
        }
      }
    } catch (e) {
      // The dialog stays open with the failure inline: nothing was reset, nothing is hidden.
      if (this.isActiveTarget(member.id, epoch)) {
        this.resetError.set(errorMessage(e));
      }
    } finally {
      if (!this.destroyRef.destroyed && seq === this.mutationSeq) this.working.set(false);
    }
  }

  protected delete(member: TeamMember): void {
    if (this.busy()) return;
    this.removalError.set('');
    this.removing.set(member);
  }

  protected async confirmRemoval(): Promise<void> {
    const member = this.removing();
    const epoch = this.session.contextEpoch();
    if (!member || this.busy()) return;
    const seq = ++this.mutationSeq;
    this.working.set(true);
    this.removalError.set('');
    try {
      await firstValueFrom(this.api.delete(member.id));
      // Snapshot before emitting: clearing the selection makes the target inactive.
      const active = this.isActiveTarget(member.id, epoch);
      if (!this.destroyRef.destroyed) this.removing.set(null);
      if (active) {
        this.selectionCleared.emit();
        await this.reloadMembers()(true);
        if (!this.destroyRef.destroyed && this.session.contextEpoch() === epoch) {
          this.toast.show(`Funcionário "${member.name}" removido com sucesso.`, {
            tone: 'success',
          });
        }
      }
    } catch (e) {
      // The dialog stays open with the failure inline so the leader can retry or cancel.
      if (this.isActiveTarget(member.id, epoch)) {
        this.removalError.set(errorMessage(e));
      }
    } finally {
      if (!this.destroyRef.destroyed && seq === this.mutationSeq) this.working.set(false);
    }
  }
}
