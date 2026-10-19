import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ActivatedRoute } from '@angular/router';
import { Auth, Session } from '../../core/auth';
import { CreatedEstablishment, TeamApi, TeamAssignment, TeamMember } from '../../core/team-api';
import { errorMessage } from '../../core/errors';
import { PageHeader } from '../../shared/ui/page-header';

@Component({
  selector: 'gf-team',
  imports: [ReactiveFormsModule, PageHeader],
  templateUrl: './team.html',
  styleUrl: './team.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Team {
  private readonly api = inject(TeamApi);
  private readonly auth = inject(Auth);
  protected readonly session = inject(Session);
  private readonly fb = inject(FormBuilder);
  protected readonly members = signal<TeamMember[]>([]);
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
  protected readonly loading = signal(false);
  protected readonly busy = signal(false);
  protected readonly creatingEstablishment = signal(false);
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly page = signal(1);
  protected readonly totalPages = signal(1);
  protected readonly query = this.fb.nonNullable.control('');
  protected readonly establishmentForm = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    timeZone: ['Europe/Lisbon', [Validators.required]],
  });
  protected readonly createForm = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    username: ['', [Validators.required, Validators.maxLength(100)]],
    email: ['', [Validators.email, Validators.maxLength(254)]],
    password: ['', [Validators.required, Validators.minLength(12)]],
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
  });
  protected readonly roles: Record<string, string> = {
    Admin: 'Responsável do gabinete',
    Reception: 'Receção',
    Practitioner: 'Funcionário',
  };
  constructor() {
    void this.initialize();
    void this.loadEstablishments();
  }
  private async initialize(): Promise<void> {
    if (this.mode === 'establishments') return;
    try {
      await firstValueFrom(this.api.ensureLeaderMember());
      await this.load();
    } catch (e) {
      this.error.set(errorMessage(e));
    }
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
  protected async load(page = 1): Promise<void> {
    if (this.loading()) return;
    this.loading.set(true);
    this.error.set('');
    try {
      const result = await firstValueFrom(this.api.list(this.query.value.trim(), page));
      this.members.set(result.items);
      this.page.set(result.page);
      this.totalPages.set(result.totalPages);
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.loading.set(false);
    }
  }
  protected select(member: TeamMember): void {
    this.selected.set(member);
    this.editForm.reset({
      name: member.name,
      active: member.active,
      transferBufferMinutes: member.transferBufferMinutes,
    });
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
      const { establishmentId, role } = this.assignmentForm.getRawValue();
      this.replace(await firstValueFrom(this.api.assign(member, establishmentId, role)));
      this.notice.set('Acesso ao estabelecimento guardado.');
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
  protected async revoke(assignment: TeamAssignment): Promise<void> {
    const member = this.selected();
    if (!member || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.notice.set('');
    try {
      await firstValueFrom(this.api.revoke(member, assignment));
      this.selected.set(null);
      await this.load();
      this.notice.set('Acesso revogado. O histórico foi conservado.');
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}
