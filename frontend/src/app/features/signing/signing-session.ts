import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  OnDestroy,
  OnInit,
  linkedSignal,
  signal,
} from '@angular/core';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { UnsavedLeaveDialog } from '../../shared/unsaved-leave-dialog';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { Auth, internalReturn, Session } from '../../core/auth';
import { errorDetails } from '../../core/errors';
import { SessionSync } from '../../core/session-sync';
import { Dialog } from '../../shared/dialog';
import { ErrorReference } from '../../shared/error-reference';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { SignedDocumentCopyView } from './signed-document-copy';
import {
  SignedDocumentCopy,
  SigningApi,
  SigningChoices,
  SigningOptionDefinition,
  SigningSessionState,
  StrokePolyline,
} from './signing-api';
import { SigningCanvas } from './signing-canvas';
import { SigningHandoff } from './signing-handoff';

type ViewPhase =
  'loading' | 'pending' | 'signed' | 'expired' | 'cancelled' | 'unavailable' | 'error';

const STALE_PREVIEW_CODES = new Set([
  'DocumentChanged',
  'DocumentHashMismatch',
  'StaleDocument',
  'PreviewOutdated',
]);

const DEFAULT_RGPD_OPTIONS: readonly SigningOptionDefinition[] = [
  {
    key: 'promotionalSms',
    label: 'Comunicações promocionais por SMS',
    description: 'Receber campanhas, novidades e ofertas por mensagem SMS.',
  },
  {
    key: 'promotionalEmail',
    label: 'Comunicações promocionais por email',
    description: 'Receber campanhas, novidades e ofertas por correio eletrónico.',
  },
];

@Component({
  selector: 'gf-signing-session',
  imports: [
    UnsavedLeaveDialog,
    SigningCanvas,
    SignedDocumentCopyView,
    Dialog,
    ErrorReference,
    ...UI_PRIMITIVES,
  ],
  templateUrl: './signing-session.html',
  styleUrls: ['./signing-session.css'],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SigningSession implements OnInit, OnDestroy {
  private readonly api = inject(SigningApi);
  private readonly handoff = inject(SigningHandoff);
  private readonly auth = inject(Auth);
  private readonly session = inject(Session);
  private readonly sessionSync = inject(SessionSync);
  private readonly router = inject(Router);

  protected readonly departure = new DraftDeparture();

  hasUnsavedChanges(): boolean {
    return (
      this.session.signingModeActive() &&
      this.phase() === 'pending' &&
      !this.unlockBusy() &&
      (this.signerName().length > 0 ||
        this.strokes().length > 0 ||
        Object.values(this.optionValues()).some((value) => value !== null))
    );
  }

  requestLeaveConfirmation() {
    return this.departure.request();
  }

  protected readonly phase = signal<ViewPhase>('loading');
  protected readonly loadError = signal('');
  protected readonly loadErrorRef = signal<string | null>(null);

  protected readonly csrfToken = signal<string | null>(null);
  protected readonly documentTitle = signal('Consentimento RGPD e comunicações');
  protected readonly renderedText = signal('');
  protected readonly renderedSha256 = signal('');
  protected readonly rendererVersion = signal(1);
  protected readonly optionDefinitions =
    signal<readonly SigningOptionDefinition[]>(DEFAULT_RGPD_OPTIONS);

  /** Null means unanswered — options are never pre-selected. */
  protected readonly optionValues = signal<Record<string, boolean | null>>({});
  protected readonly signerName = signal('');
  protected readonly strokes = signal<StrokePolyline[]>([]);
  /** In-memory only undo buffer for accidental "Limpar"; wiped on session end or destroy. */
  protected readonly clearedStrokes = signal<StrokePolyline[] | null>(null);

  protected readonly previewPending = signal(false);
  protected readonly previewError = signal('');
  private previewSeq = 0;
  protected readonly submitting = signal(false);
  protected readonly submitError = signal('');
  protected readonly submitErrorRef = signal<string | null>(null);

  protected readonly copyLoading = signal(false);
  protected readonly copyError = signal('');
  protected readonly copyErrorRef = signal<string | null>(null);
  protected readonly signedCopy = signal<SignedDocumentCopy | null>(null);

  protected readonly unlockDialogOpen = signal(false);
  protected readonly pin = signal('');
  protected readonly unlockBusy = signal(false);
  protected readonly unlockError = signal('');
  protected readonly unlockErrorRef = signal<string | null>(null);
  protected readonly hasDistinctIssuer = signal(false);
  protected readonly abandonConfirming = signal(false);
  /** Only the request's witness or issuer may leave the tablet; the backend resolves both. */
  protected readonly unlockActor = signal<'issuer' | 'witness'>('witness');

  protected readonly clinicTimeZone = computed(() => this.session.timeZone() || 'Europe/Lisbon');

  protected readonly missingRequirements = computed<string[]>(() => {
    const missing: string[] = [];
    const values = this.optionValues();
    for (const def of this.optionDefinitions()) {
      const value = values[def.key];
      if (value !== true && value !== false) {
        missing.push(`escolher Sim ou Não em «${def.label}»`);
      }
    }
    if (this.signerName().trim().length < 2) {
      missing.push('indicar o nome completo de quem assina');
    }
    if (this.strokes().length === 0) {
      missing.push('desenhar a assinatura na área indicada');
    }
    if (this.previewPending()) {
      missing.push('aguardar a atualização do documento');
    } else if (!this.renderedSha256()) {
      missing.push('atualizar a pré-visualização do documento');
    }
    return missing;
  });

  protected readonly canConfirm = computed(
    () =>
      this.phase() === 'pending' &&
      !this.submitting() &&
      !this.previewPending() &&
      this.missingRequirements().length === 0,
  );

  protected readonly missingExplanation = computed(() => {
    const items = this.missingRequirements();
    if (items.length === 0) return '';
    return `Para confirmar, falta: ${items.join('; ')}.`;
  });
  protected readonly blockedConfirmation = linkedSignal({
    source: this.missingExplanation,
    computation: () => '',
  });

  ngOnInit(): void {
    void this.initializeSession();
  }

  ngOnDestroy(): void {
    this.wipeSignatureMemory();
  }

  private wipeSignatureMemory(): void {
    this.clearedStrokes.set(null);
    this.strokes.set([]);
  }

  protected async initializeSession(): Promise<void> {
    this.wipeSignatureMemory();
    this.phase.set('loading');
    this.loadError.set('');
    this.loadErrorRef.set(null);

    const staged = this.handoff.consume();
    if (staged) {
      try {
        await firstValueFrom(this.api.openSession(staged.requestId, staged.accessSecret));
        this.session.setSigningMode(true);
      } catch (error) {
        await this.handleTerminalOrLoadError(error);
        return;
      }
    }

    await this.loadCurrentSession();
  }

  protected async loadCurrentSession(): Promise<void> {
    this.wipeSignatureMemory();
    this.phase.set('loading');
    this.loadError.set('');
    this.loadErrorRef.set(null);
    try {
      const state = await firstValueFrom(this.api.getSession());
      this.session.setSigningMode(true);
      this.applySessionState(state);
    } catch (error) {
      // A closed request still locks the tablet until PIN exit or abandonment.
      if (error instanceof HttpErrorResponse && (error.status === 410 || error.status === 409)) {
        this.session.setSigningMode(true);
      }
      await this.handleTerminalOrLoadError(error);
    }
  }

  private applySessionState(state: SigningSessionState): void {
    this.wipeSignatureMemory();
    this.csrfToken.set(state.csrfToken ?? null);
    this.hasDistinctIssuer.set(Boolean(state.hasDistinctIssuer));

    if (state.status === 'Signed') {
      this.phase.set('signed');
      void this.loadSignedCopy();
      return;
    }
    if (state.status === 'Expired') {
      this.phase.set('expired');
      return;
    }
    if (state.status === 'Cancelled') {
      this.phase.set('cancelled');
      return;
    }

    const definitions =
      state.options && state.options.length > 0 ? state.options : DEFAULT_RGPD_OPTIONS;
    this.optionDefinitions.set(definitions);

    // Initialize every option explicitly to null (never pre-selected).
    const initialOptions: Record<string, boolean | null> = {};
    for (const def of definitions) {
      initialOptions[def.key] = null;
    }
    this.optionValues.set(initialOptions);
    this.documentTitle.set(state.title || 'Consentimento RGPD e comunicações');
    this.renderedText.set(state.renderedText ?? '');
    this.renderedSha256.set(state.renderedSha256 ?? '');
    this.rendererVersion.set(state.rendererVersion ?? 1);
    this.phase.set('pending');
  }

  private async handleTerminalOrLoadError(error: unknown): Promise<void> {
    this.wipeSignatureMemory();
    if (error instanceof HttpErrorResponse) {
      if (error.status === 410) {
        void this.loadExitOptions();
        this.phase.set('expired');
        return;
      }
      if (error.status === 409) {
        void this.loadExitOptions();
        this.phase.set('cancelled');
        return;
      }
      if (error.status === 401) {
        // A session closed on another device answers 401 on GET /session while its cookie still
        // locks the team API (423). Probing /session/csrf distinguishes that from no cookie.
        try {
          const { token } = await firstValueFrom(this.api.getSessionCsrf());
          this.session.setSigningMode(true);
          this.csrfToken.set(token);
          void this.loadExitOptions();
          this.phase.set('cancelled');
          return;
        } catch {
          this.phase.set('unavailable');
          return;
        }
      }
      if (error.status === 404) {
        this.phase.set('unavailable');
        return;
      }
    }
    const details = errorDetails(error);
    this.loadError.set(details.message);
    this.loadErrorRef.set(details.reference);
    this.phase.set('error');
  }

  /** Closed requests answer 410/409 on GET /session, so the issuer/witness choice comes from the
   * dedicated exit-options call; a failure keeps the previous value (witness only). */
  private async loadExitOptions(): Promise<void> {
    try {
      const options = await firstValueFrom(this.api.getExitOptions());
      this.hasDistinctIssuer.set(Boolean(options.hasDistinctIssuer));
    } catch {
      // The unlock dialog still works with the witness default.
    }
  }

  protected selectOption(key: string, value: boolean): void {
    if (this.submitting()) return;
    this.optionValues.update((current) => ({ ...current, [key]: value }));
    this.submitError.set('');
    void this.refreshPreview();
  }

  private currentPreviewChoices(): SigningChoices {
    const values = this.optionValues();
    return {
      promotionalSms: values['promotionalSms'] === true,
      promotionalEmail: values['promotionalEmail'] === true,
    };
  }

  protected async refreshPreview(): Promise<void> {
    const token = this.csrfToken();
    if (!token) return;
    const seq = ++this.previewSeq;
    this.previewPending.set(true);
    this.previewError.set('');
    try {
      const result = await firstValueFrom(this.api.preview(this.currentPreviewChoices(), token));
      if (seq !== this.previewSeq) return;
      this.renderedText.set(result.renderedText);
      this.renderedSha256.set(result.renderedSha256);
      this.rendererVersion.set(result.rendererVersion);
    } catch (error) {
      if (seq !== this.previewSeq) return;
      if (error instanceof HttpErrorResponse && error.status === 410) {
        this.wipeSignatureMemory();
        this.phase.set('expired');
        return;
      }
      if (error instanceof HttpErrorResponse && error.status === 409) {
        this.wipeSignatureMemory();
        this.phase.set('cancelled');
        return;
      }
      this.previewError.set(
        'Não foi possível atualizar o documento com as opções escolhidas. Tente novamente antes de confirmar.',
      );
    } finally {
      if (seq === this.previewSeq) {
        this.previewPending.set(false);
      }
    }
  }

  protected updateSignerName(value: string): void {
    this.signerName.set(value);
    if (this.submitError()) {
      this.submitError.set('');
      this.submitErrorRef.set(null);
    }
  }

  protected updateStrokes(next: StrokePolyline[]): void {
    this.strokes.set(next);
    if (next.length > 0 && this.clearedStrokes()) {
      this.clearedStrokes.set(null);
    }
    if (this.submitError()) {
      this.submitError.set('');
      this.submitErrorRef.set(null);
    }
  }

  protected clearSignature(): void {
    if (this.submitting()) return;
    const current = this.strokes();
    if (current.length === 0) return;
    this.clearedStrokes.set(current.map((stroke) => stroke.map(([x, y]) => [x, y] as const)));
    this.strokes.set([]);
    this.submitError.set('');
    this.submitErrorRef.set(null);
  }

  protected undoClearSignature(): void {
    if (this.submitting()) return;
    const previous = this.clearedStrokes();
    if (!previous || previous.length === 0) return;
    this.strokes.set(previous);
    this.clearedStrokes.set(null);
    this.submitError.set('');
    this.submitErrorRef.set(null);
  }

  protected async confirmSignature(): Promise<void> {
    if (!this.canConfirm()) {
      if (!this.submitting()) this.blockedConfirmation.set(this.missingExplanation());
      return;
    }
    const token = this.csrfToken();
    if (!token) {
      this.submitError.set(
        'A sessão de assinatura não tem validação ativa. Atualize a página e tente novamente.',
      );
      return;
    }
    const confirmedOptions = this.readConfirmedChoices();
    if (!confirmedOptions) return;

    this.submitting.set(true);
    this.submitError.set('');
    this.submitErrorRef.set(null);

    try {
      await firstValueFrom(
        this.api.sign(
          {
            options: confirmedOptions,
            signerName: this.signerName().trim(),
            strokes: this.strokes(),
            expectedRenderedSha256: this.renderedSha256(),
            rendererVersion: this.rendererVersion(),
          },
          token,
        ),
      );
      this.wipeSignatureMemory();
      this.phase.set('signed');
      await this.loadSignedCopy();
    } catch (error) {
      this.reportSignatureError(error);
    } finally {
      this.submitting.set(false);
    }
  }

  private readConfirmedChoices(): SigningChoices | null {
    const values = this.optionValues();
    const promotionalSms = values['promotionalSms'];
    const promotionalEmail = values['promotionalEmail'];
    if (typeof promotionalSms !== 'boolean' || typeof promotionalEmail !== 'boolean') {
      return null;
    }
    return { promotionalSms, promotionalEmail };
  }

  private reportSignatureError(error: unknown): void {
    if (error instanceof HttpErrorResponse) {
      if (error.status === 410) {
        this.wipeSignatureMemory();
        this.phase.set('expired');
        return;
      }
      if (error.status === 409) {
        const code = String(error.error?.code ?? '');
        if (STALE_PREVIEW_CODES.has(code)) {
          this.submitError.set(
            'O documento foi atualizado. Reveja o texto apresentado e confirme novamente a assinatura.',
          );
          void this.refreshPreview();
          return;
        }
        this.wipeSignatureMemory();
        this.phase.set('cancelled');
        return;
      }
    }
    // Recoverable/network error: strokes, choices and signer name stay intact in memory.
    const details = errorDetails(error);
    this.submitError.set(
      `${details.message} A sua assinatura e opções foram mantidas para poder tentar novamente.`,
    );
    this.submitErrorRef.set(details.reference);
  }

  protected async loadSignedCopy(): Promise<void> {
    this.copyLoading.set(true);
    this.copyError.set('');
    this.copyErrorRef.set(null);
    try {
      const copy = await firstValueFrom(this.api.getSessionCopy());
      this.signedCopy.set(copy);
    } catch (error) {
      const details = errorDetails(error);
      this.copyError.set(
        `${details.message} Pode tentar carregar a cópia novamente sem voltar a assinar.`,
      );
      this.copyErrorRef.set(details.reference);
    } finally {
      this.copyLoading.set(false);
    }
  }

  protected openUnlockDialog(): void {
    this.pin.set('');
    this.unlockError.set('');
    this.abandonConfirming.set(false);
    this.unlockActor.set(this.hasDistinctIssuer() ? 'issuer' : 'witness');
    this.unlockDialogOpen.set(true);
  }

  protected closeUnlockDialog(): void {
    if (this.unlockBusy()) return;
    this.pin.set('');
    this.unlockError.set('');
    this.abandonConfirming.set(false);
    this.unlockDialogOpen.set(false);
  }

  protected async submitUnlock(event: Event): Promise<void> {
    event.preventDefault();
    const pinValue = this.pin().trim();
    if (!pinValue || this.unlockBusy()) return;

    this.unlockBusy.set(true);
    this.unlockError.set('');
    this.unlockErrorRef.set(null);
    try {
      await firstValueFrom(
        this.api.unlock(
          {
            actor: this.unlockActor() === 'issuer' ? 'issuer' : null,
            pin: pinValue,
          },
          this.csrfToken(),
        ),
      );
      this.unlockDialogOpen.set(false);
      this.pin.set('');
      this.wipeSignatureMemory();
      await this.leaveSigningMode();
    } catch (error) {
      this.pin.set('');
      if (error instanceof HttpErrorResponse && error.status === 403) {
        this.unlockError.set('PIN inválido ou colaborador sem PIN definido.');
      } else if (error instanceof HttpErrorResponse && error.status === 409) {
        this.unlockError.set(
          'Ainda existe uma assinatura pendente. Conclua ou cancele o pedido antes de sair.',
        );
      } else {
        const details = errorDetails(error);
        this.unlockError.set(details.message);
        this.unlockErrorRef.set(details.reference);
      }
    } finally {
      this.unlockBusy.set(false);
    }
  }

  protected async abandonSession(): Promise<void> {
    if (this.unlockBusy()) return;
    this.unlockBusy.set(true);
    this.unlockError.set('');
    this.unlockErrorRef.set(null);
    try {
      await firstValueFrom(this.api.abandon(this.csrfToken()));
      this.unlockDialogOpen.set(false);
      this.pin.set('');
      this.abandonConfirming.set(false);
      this.wipeSignatureMemory();
      this.handoff.clearAll();
      this.session.setSigningMode(false);
      Auth.terminateLocalSession(this.auth, this.sessionSync);
      await this.router.navigate(['/entrar'], { replaceUrl: true });
    } catch (error) {
      const details = errorDetails(error);
      this.unlockError.set(details.message);
      this.unlockErrorRef.set(details.reference);
    } finally {
      this.unlockBusy.set(false);
    }
  }

  protected async leaveWithoutSession(): Promise<void> {
    await this.leaveSigningMode();
  }

  private async leaveSigningMode(): Promise<void> {
    this.wipeSignatureMemory();
    const returnUrl = this.handoff.returnUrl();
    this.handoff.clearAll();
    this.session.setSigningMode(false);
    const staffValid = await this.auth.restore();
    if (staffValid) {
      await this.router.navigateByUrl(internalReturn(returnUrl, '/hoje'), { replaceUrl: true });
    } else {
      await this.router.navigate(['/entrar'], { replaceUrl: true });
    }
  }
}
