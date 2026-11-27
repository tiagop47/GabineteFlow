import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  OnInit,
  signal,
} from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { Auth, internalReturn, Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import { Dialog } from '../../shared/dialog';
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
  imports: [SigningCanvas, SignedDocumentCopyView, Dialog, ...UI_PRIMITIVES],
  templateUrl: './signing-session.html',
  styleUrls: ['./signing-session.css'],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SigningSession implements OnInit {
  private readonly api = inject(SigningApi);
  private readonly handoff = inject(SigningHandoff);
  private readonly auth = inject(Auth);
  private readonly session = inject(Session);
  private readonly router = inject(Router);

  protected readonly phase = signal<ViewPhase>('loading');
  protected readonly loadError = signal('');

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

  protected readonly previewPending = signal(false);
  protected readonly previewError = signal('');
  private previewSeq = 0;
  protected readonly submitting = signal(false);
  protected readonly submitError = signal('');

  protected readonly copyLoading = signal(false);
  protected readonly copyError = signal('');
  protected readonly signedCopy = signal<SignedDocumentCopy | null>(null);

  protected readonly unlockDialogOpen = signal(false);
  protected readonly pin = signal('');
  protected readonly unlockBusy = signal(false);
  protected readonly unlockError = signal('');
  protected readonly hasDistinctIssuer = signal(false);
  protected readonly abandonConfirming = signal(false);
  /** 'self' is the logged staff member; 'issuer'/'witness' let the backend resolve from the request even after reload. */
  protected readonly unlockActor = signal<'self' | 'issuer' | 'witness'>('witness');

  protected readonly clinicTimeZone = computed(() => this.session.timeZone() || 'Europe/Lisbon');

  /** The logged collaborator can only unlock with their own PIN when they have a staff member record. */
  protected readonly unlockSelf = computed(() => {
    const user = this.session.user();
    return user?.staffMemberId ? { id: user.staffMemberId, name: user.name } : null;
  });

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

  ngOnInit(): void {
    void this.initializeSession();
  }

  protected async initializeSession(): Promise<void> {
    this.phase.set('loading');
    this.loadError.set('');

    const staged = this.handoff.consume();
    if (staged) {
      try {
        await firstValueFrom(this.api.openSession(staged.requestId, staged.accessSecret));
      } catch (error) {
        await this.handleTerminalOrLoadError(error);
        return;
      }
    }

    await this.loadCurrentSession();
  }

  protected async loadCurrentSession(): Promise<void> {
    this.phase.set('loading');
    this.loadError.set('');
    try {
      const state = await firstValueFrom(this.api.getSession());
      this.applySessionState(state);
    } catch (error) {
      await this.handleTerminalOrLoadError(error);
    }
  }

  private applySessionState(state: SigningSessionState): void {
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
    if (error instanceof HttpErrorResponse) {
      if (error.status === 410) {
        this.phase.set('expired');
        return;
      }
      if (error.status === 409) {
        this.phase.set('cancelled');
        return;
      }
      if (error.status === 401) {
        // A session closed on another device answers 401 on GET /session while its cookie still
        // locks the team API (423). Probing /session/csrf distinguishes that from no cookie.
        try {
          const { token } = await firstValueFrom(this.api.getSessionCsrf());
          this.csrfToken.set(token);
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
    this.loadError.set(errorMessage(error));
    this.phase.set('error');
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
        this.phase.set('expired');
        return;
      }
      if (error instanceof HttpErrorResponse && error.status === 409) {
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
    if (this.submitError()) this.submitError.set('');
  }

  protected updateStrokes(next: StrokePolyline[]): void {
    this.strokes.set(next);
    if (this.submitError()) this.submitError.set('');
  }

  protected clearSignature(): void {
    this.strokes.set([]);
    this.submitError.set('');
  }

  protected async confirmSignature(): Promise<void> {
    if (!this.canConfirm()) return;
    const token = this.csrfToken();
    if (!token) {
      this.submitError.set(
        'A sessão de assinatura não tem validação ativa. Atualize a página e tente novamente.',
      );
      return;
    }

    const values = this.optionValues();
    const promotionalSms = values['promotionalSms'];
    const promotionalEmail = values['promotionalEmail'];
    if (
      (promotionalSms !== true && promotionalSms !== false) ||
      (promotionalEmail !== true && promotionalEmail !== false)
    ) {
      return;
    }
    const confirmedOptions: SigningChoices = { promotionalSms, promotionalEmail };

    this.submitting.set(true);
    this.submitError.set('');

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
      this.phase.set('signed');
      await this.loadSignedCopy();
    } catch (error) {
      if (error instanceof HttpErrorResponse) {
        if (error.status === 410) {
          this.phase.set('expired');
          return;
        }
        if (error.status === 409) {
          const code = String(error.error?.code ?? '');
          if (
            code === 'DocumentChanged' ||
            code === 'DocumentHashMismatch' ||
            code === 'StaleDocument' ||
            code === 'PreviewOutdated'
          ) {
            this.submitError.set(
              'O documento foi atualizado. Reveja o texto apresentado e confirme novamente a assinatura.',
            );
            void this.refreshPreview();
            return;
          }
          this.phase.set('cancelled');
          return;
        }
      }
      // Recoverable/network error: strokes, choices and signer name stay intact in memory.
      this.submitError.set(
        `${errorMessage(error)} A sua assinatura e opções foram mantidas para poder tentar novamente.`,
      );
    } finally {
      this.submitting.set(false);
    }
  }

  protected async loadSignedCopy(): Promise<void> {
    this.copyLoading.set(true);
    this.copyError.set('');
    try {
      const copy = await firstValueFrom(this.api.getSessionCopy());
      this.signedCopy.set(copy);
    } catch (error) {
      this.copyError.set(
        `${errorMessage(error)} Pode tentar carregar a cópia novamente sem voltar a assinar.`,
      );
    } finally {
      this.copyLoading.set(false);
    }
  }

  protected openUnlockDialog(): void {
    this.pin.set('');
    this.unlockError.set('');
    this.abandonConfirming.set(false);
    this.unlockActor.set(
      this.unlockSelf() ? 'self' : this.hasDistinctIssuer() ? 'issuer' : 'witness',
    );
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
    try {
      await firstValueFrom(
        this.api.unlock(
          {
            staffMemberId: this.unlockActor() === 'self' ? (this.unlockSelf()?.id ?? null) : null,
            actor: this.unlockActor() === 'issuer' ? 'issuer' : null,
            pin: pinValue,
          },
          this.csrfToken(),
        ),
      );
      this.unlockDialogOpen.set(false);
      this.pin.set('');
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
        this.unlockError.set(errorMessage(error));
      }
    } finally {
      this.unlockBusy.set(false);
    }
  }

  protected async abandonSession(): Promise<void> {
    if (this.unlockBusy()) return;
    this.unlockBusy.set(true);
    this.unlockError.set('');
    try {
      await firstValueFrom(this.api.abandon(this.csrfToken()));
      this.unlockDialogOpen.set(false);
      this.pin.set('');
      this.abandonConfirming.set(false);
      this.handoff.clearAll();
      this.session.user.set(null);
      this.session.signingModeActive.set(false);
      await this.router.navigate(['/entrar'], { replaceUrl: true });
    } catch (error) {
      this.unlockError.set(errorMessage(error));
    } finally {
      this.unlockBusy.set(false);
    }
  }

  protected async leaveWithoutSession(): Promise<void> {
    await this.leaveSigningMode();
  }

  private async leaveSigningMode(): Promise<void> {
    const returnUrl = this.handoff.returnUrl();
    this.handoff.clearAll();
    const staffValid = await this.auth.restore();
    if (staffValid) {
      await this.router.navigateByUrl(internalReturn(returnUrl, '/hoje'), { replaceUrl: true });
    } else {
      await this.router.navigate(['/entrar'], { replaceUrl: true });
    }
  }
}
