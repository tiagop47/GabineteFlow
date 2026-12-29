import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  input,
  signal,
} from '@angular/core';
import { DOCUMENT } from '@angular/common';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { Session } from '../../core/auth';
import { injectClinicOperation } from '../../core/clinic-operation';
import { dateLabel, localDate, timeLabel } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { Patient } from '../../core/models';
import { TeamApi } from '../../core/team-api';
import { Dialog } from '../../shared/dialog';
import { LoadError } from '../../shared/load-error';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { PRINT_ISOLATION_CLASS, SignedDocumentCopyView } from '../signing/signed-document-copy';
import {
  SignedDocumentCopy,
  SigningApi,
  SigningRequestStatus,
  SigningRequestSummary,
} from '../signing/signing-api';
import { SigningHandoff } from '../signing/signing-handoff';

interface WitnessOption {
  id: string;
  name: string;
}

const STATUS_LABELS: Record<SigningRequestStatus, string> = {
  Pending: 'Pendente',
  Signed: 'Assinado',
  Cancelled: 'Cancelado',
  Expired: 'Expirado',
};

const STATUS_TONES: Record<
  SigningRequestStatus,
  'neutral' | 'success' | 'warning' | 'danger' | 'info'
> = {
  Pending: 'warning',
  Signed: 'success',
  Cancelled: 'neutral',
  Expired: 'danger',
};

@Component({
  selector: 'gf-patient-signatures',
  imports: [Dialog, LoadError, SignedDocumentCopyView, ...UI_PRIMITIVES],
  templateUrl: './patient-signatures.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PatientSignatures {
  readonly patient = input.required<Patient>();

  private readonly signingApi = inject(SigningApi);
  private readonly handoff = inject(SigningHandoff);
  private readonly teamApi = inject(TeamApi);
  private readonly router = inject(Router);
  private readonly savePinOp = injectClinicOperation();
  private readonly startSigningOp = injectClinicOperation();
  private readonly cancelOp = injectClinicOperation();
  private readonly copyOp = injectClinicOperation();
  private readonly witnessesOp = injectClinicOperation();
  protected readonly session = inject(Session);

  protected readonly requests = signal<SigningRequestSummary[]>([]);
  protected readonly loading = signal(true);
  protected readonly error = signal('');
  protected readonly refresh = signal(0);

  hasUnsavedChanges(): boolean {
    return (
      this.collectDialogOpen() &&
      Boolean(this.selectedWitnessId() || this.inlinePin() || this.inlinePinConfirm())
    );
  }

  protected readonly collectDialogOpen = signal(false);
  protected readonly witnessOptions = signal<WitnessOption[]>([]);
  protected readonly witnessLoading = signal(false);
  protected readonly witnessError = signal('');
  protected readonly selectedWitnessId = signal('');
  protected readonly createBusy = signal(false);
  protected readonly createError = signal('');

  protected readonly inlinePin = signal('');
  protected readonly inlinePinConfirm = signal('');
  protected readonly inlinePinBusy = signal(false);
  protected readonly inlinePinError = signal('');
  protected readonly inlinePinSaved = signal(false);

  protected readonly showInlinePinSetup = computed(() => {
    const user = this.session.user();
    return Boolean(user?.staffMemberId && user.hasSigningPin === false);
  });

  protected readonly needsOwnPin = computed(() => {
    const user = this.session.user();
    if (!user?.staffMemberId || user.hasSigningPin !== false) return false;
    const witnessId = this.selectedWitnessId().trim();
    return !witnessId || witnessId === user.staffMemberId;
  });

  protected readonly cancelRequestId = signal<string | null>(null);
  protected readonly cancelBusyId = signal<string | null>(null);
  protected readonly cancelError = signal('');

  protected readonly copyDialogOpen = signal(false);
  protected readonly copyLoading = signal(false);
  protected readonly copyError = signal('');
  protected readonly activeCopyDocumentId = signal<string | null>(null);
  protected readonly activeCopy = signal<SignedDocumentCopy | null>(null);

  protected readonly canCollect = computed(() => {
    const roles = this.session.user()?.roles ?? [];
    return this.session.isAdmin() || roles.includes('Reception');
  });

  protected readonly isLeader = computed(
    () => this.session.user()?.organizationRole === 'Leader' || this.session.isAdmin(),
  );

  protected readonly latestRequest = computed<SigningRequestSummary | null>(() => {
    const list = this.requests();
    return list.length > 0 ? list[0] : null;
  });

  protected readonly pendingRequest = computed<SigningRequestSummary | null>(
    () => this.requests().find((item) => item.status === 'Pending') ?? null,
  );

  protected readonly latestSigned = computed<SigningRequestSummary | null>(
    () => this.requests().find((item) => item.status === 'Signed' && item.signedDocumentId) ?? null,
  );

  protected readonly canStartNew = computed(() => {
    const p = this.patient();
    return this.canCollect() && p.active && !p.isAnonymized && !this.pendingRequest();
  });

  constructor() {
    // Also while the copy loads or failed: browser printing must never carry the record.
    const root = inject(DOCUMENT).documentElement;
    effect((onCleanup) => {
      if (!this.copyDialogOpen()) return;
      root.classList.add(PRINT_ISOLATION_CLASS);
      onCleanup(() => root.classList.remove(PRINT_ISOLATION_CLASS));
    });
    effect((onCleanup) => {
      const patientId = this.patient().id;
      this.refresh();
      if (!this.canCollect()) {
        this.requests.set([]);
        this.loading.set(false);
        return;
      }
      this.loading.set(true);
      this.error.set('');
      const sub = this.signingApi.listSigningRequests(patientId).subscribe({
        next: (items) => {
          this.requests.set(items);
          this.loading.set(false);
        },
        error: (err) => {
          this.error.set(errorMessage(err));
          this.loading.set(false);
        },
      });
      onCleanup(() => sub.unsubscribe());
    });
  }

  protected statusLabel(status: SigningRequestStatus): string {
    return STATUS_LABELS[status] ?? status;
  }

  protected statusTone(
    status: SigningRequestStatus,
  ): 'neutral' | 'success' | 'warning' | 'danger' | 'info' {
    return STATUS_TONES[status] ?? 'neutral';
  }

  protected formatDateTime(iso: string | null | undefined): string {
    if (!iso) return '—';
    try {
      const tz = this.session.timeZone();
      return `${dateLabel(localDate(iso, tz), true)} às ${timeLabel(iso, tz)}`;
    } catch {
      return iso;
    }
  }

  protected reload(): void {
    this.refresh.update((n) => n + 1);
  }

  protected openCollectDialog(): void {
    this.createError.set('');
    this.witnessError.set('');
    this.inlinePin.set('');
    this.inlinePinConfirm.set('');
    this.inlinePinError.set('');
    this.inlinePinSaved.set(false);
    const currentUser = this.session.user();
    const defaultWitnessId = currentUser?.staffMemberId ?? '';
    const defaultOptions: WitnessOption[] = defaultWitnessId
      ? [{ id: defaultWitnessId, name: `${currentUser?.name || 'Utilizador atual'} (atual)` }]
      : [];
    this.witnessOptions.set(defaultOptions);
    this.selectedWitnessId.set(defaultWitnessId);
    this.collectDialogOpen.set(true);

    if (this.session.canManageTeam()) {
      void this.loadWitnesses(defaultWitnessId);
    }
  }

  protected retryWitnesses(): void {
    if (this.witnessLoading() || !this.session.canManageTeam()) return;
    void this.loadWitnesses(this.session.user()?.staffMemberId ?? '');
  }

  private async loadWitnesses(defaultWitnessId: string): Promise<void> {
    const patientId = this.patient().id;
    const op = this.witnessesOp.begin();
    this.witnessLoading.set(true);
    this.witnessError.set('');
    try {
      const result = await firstValueFrom(this.teamApi.list('', 1, true));
      if (!op.current() || this.patient().id !== patientId) return;
      const clinicId = this.session.establishmentId() ?? this.session.user()?.clinicId ?? null;
      const eligible = result.items
        .filter(
          (member) =>
            member.active &&
            (!clinicId ||
              member.assignments.some((a) => a.establishmentId === clinicId && a.active)),
        )
        .map((member) => ({
          id: member.id,
          name: member.id === defaultWitnessId ? `${member.name} (atual)` : member.name,
        }));

      if (eligible.length > 0) {
        this.witnessOptions.set(eligible);
        if (!this.selectedWitnessId()) {
          this.selectedWitnessId.set(eligible[0].id);
        }
      }
    } catch (err) {
      if (op.current() && this.patient().id === patientId) {
        this.witnessError.set(errorMessage(err));
      }
    } finally {
      if (op.ownsBusy()) this.witnessLoading.set(false);
    }
  }

  protected closeCollectDialog(): void {
    if (this.createBusy() || this.inlinePinBusy()) return;
    this.collectDialogOpen.set(false);
    this.createError.set('');
    this.witnessError.set('');
    this.inlinePinError.set('');
  }

  protected async saveInlinePin(): Promise<void> {
    const staffId = this.session.user()?.staffMemberId;
    if (!staffId || this.inlinePinBusy()) return;
    const pin = this.inlinePin().trim();
    const confirm = this.inlinePinConfirm().trim();
    if (!/^[0-9]{4,8}$/.test(pin)) {
      this.inlinePinError.set('O PIN deve ter entre 4 e 8 algarismos.');
      return;
    }
    if (pin !== confirm) {
      this.inlinePinError.set('Os PINs não coincidem.');
      return;
    }
    const op = this.savePinOp.begin();
    this.inlinePinBusy.set(true);
    this.inlinePinError.set('');
    try {
      await firstValueFrom(this.teamApi.setPin(staffId, pin));
      if (!op.current()) return;
      this.session.user.update((u) => (u ? { ...u, hasSigningPin: true } : u));
      this.inlinePin.set('');
      this.inlinePinConfirm.set('');
      this.inlinePinSaved.set(true);
      this.createError.set('');
    } catch (err) {
      if (op.current()) this.inlinePinError.set(errorMessage(err));
    } finally {
      if (op.ownsBusy()) this.inlinePinBusy.set(false);
    }
  }

  protected async startSigning(event: Event): Promise<void> {
    event.preventDefault();
    const witnessId = this.selectedWitnessId().trim();
    if (!witnessId || this.createBusy()) {
      this.createError.set('Escolha a testemunha da equipa antes de iniciar a assinatura.');
      return;
    }

    const patientId = this.patient().id;
    const op = this.startSigningOp.begin();
    this.createBusy.set(true);
    this.createError.set('');
    try {
      const created = await firstValueFrom(
        this.signingApi.createSigningRequest({
          patientId,
          witnessStaffMemberId: witnessId,
        }),
      );
      if (!op.current() || this.patient().id !== patientId) return;
      this.handoff.stage({
        requestId: created.requestId,
        accessSecret: created.accessSecret,
        returnUrl: `/pacientes/${patientId}`,
      });
      this.collectDialogOpen.set(false);
      const navigated = await this.router.navigate(['/assinar']);
      if (!navigated) {
        this.handoff.clearAll();
        if (op.current() && this.patient().id === patientId) this.reload();
      }
    } catch (err) {
      if (op.current() && this.patient().id === patientId) {
        this.createError.set(errorMessage(err));
      }
    } finally {
      if (op.ownsBusy()) this.createBusy.set(false);
    }
  }

  protected askCancel(requestId: string): void {
    this.cancelError.set('');
    this.cancelRequestId.set(requestId);
  }

  protected async cancelPending(requestId: string): Promise<void> {
    if (this.cancelBusyId() || this.pendingRequest()?.id !== requestId) return;
    const patientId = this.patient().id;
    const op = this.cancelOp.begin();
    this.cancelBusyId.set(requestId);
    this.cancelError.set('');
    try {
      await firstValueFrom(this.signingApi.cancelSigningRequest(requestId));
      if (!op.current() || this.patient().id !== patientId) return;
      this.cancelRequestId.set(null);
      this.reload();
    } catch (err) {
      if (op.current() && this.patient().id === patientId) {
        this.cancelError.set(errorMessage(err));
      }
    } finally {
      if (op.ownsBusy()) this.cancelBusyId.set(null);
    }
  }

  protected async openCopyDialog(signedDocumentId: string): Promise<void> {
    const patientId = this.patient().id;
    const op = this.copyOp.begin();
    this.activeCopyDocumentId.set(signedDocumentId);
    this.copyDialogOpen.set(true);
    this.copyLoading.set(true);
    this.copyError.set('');
    this.activeCopy.set(null);
    const stale = () => !op.current() || this.patient().id !== patientId || !this.copyDialogOpen();
    try {
      const copy = await firstValueFrom(this.signingApi.getSignedDocumentCopy(signedDocumentId));
      if (stale()) return;
      this.activeCopy.set(copy);
    } catch (err) {
      if (!stale()) this.copyError.set(errorMessage(err));
    } finally {
      if (op.ownsBusy()) this.copyLoading.set(false);
    }
  }

  protected retryCopy(): void {
    const documentId = this.activeCopyDocumentId();
    if (!documentId || this.copyLoading()) return;
    void this.openCopyDialog(documentId);
  }

  protected closeCopyDialog(): void {
    this.copyDialogOpen.set(false);
    this.activeCopyDocumentId.set(null);
    this.activeCopy.set(null);
    this.copyError.set('');
  }
}
