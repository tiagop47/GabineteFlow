import { ChangeDetectionStrategy, Component, ElementRef, input, viewChild } from '@angular/core';
import { ReactiveFormsModule } from '@angular/forms';
import { Dialog } from '../../shared/dialog';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import type { PortalPreIntakeState } from './patient-portal-pre-intake';
import type { PortalRequestsState } from './patient-portal-requests';

/** Pre-intake form, read-only view and consent revocation for one appointment. */
@Component({
  // Attribute selector: the card's own <section> is the host, so it stays a direct child of <main>.
  // eslint-disable-next-line @angular-eslint/component-selector
  selector: 'section[gfPortalPreIntake]',
  imports: [Dialog, ReactiveFormsModule, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @let state = preIntake();
    <div class="flex flex-col gap-1">
      <h2
        #preIntakeHeading
        id="pre-intake-title"
        tabindex="-1"
        class="m-0 text-lg font-semibold focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-700"
      >
        Pré-ficha antes da marcação
      </h2>
      @if (state.preIntakeTargetLabel(); as target) {
        <p class="m-0 text-sm text-muted">{{ target }}</p>
      }
    </div>
    <p class="m-0 text-sm text-muted">Opcional — ajuda o profissional a preparar a sua marcação.</p>
    @if (state.preIntakeNotice(); as notice) {
      <gf-alert tone="success">{{ notice }}</gf-alert>
    }
    @if (state.preIntakeLoading()) {
      <p class="sr-only" role="status">A carregar a pré-ficha…</p>
      <div class="flex flex-col gap-3" aria-hidden="true">
        <gf-skeleton width="full" />
        <gf-skeleton width="full" />
        <gf-skeleton width="three-quarters" />
      </div>
    } @else {
      @if (state.preIntakeError()) {
        <gf-alert tone="danger">{{ state.preIntakeError() }}</gf-alert>
        @if (state.preIntakeLoadFailed()) {
          <div class="flex flex-wrap items-center gap-2">
            <button gfButton variant="secondary" type="button" (click)="state.reloadPreIntake()">
              Tentar novamente
            </button>
            <button gfButton variant="quiet" type="button" (click)="state.requestClose()">
              Fechar
            </button>
          </div>
        }
      }
      @if (state.preIntakeStale()) {
        <button gfButton variant="secondary" type="button" (click)="state.reloadPreIntake()">
          Recarregar
        </button>
      }
      @if (state.preIntakeFormVisible()) {
        <form
          #preIntakeForm
          class="flex flex-col gap-4"
          (submit)="$event.preventDefault(); state.savePreIntake()"
        >
          @if (state.expiredDraft()) {
            <p class="m-0 text-sm text-muted">
              Pode copiar as respostas antes de fechar a pré-ficha.
            </p>
          }
          <label class="flex flex-col gap-1 text-sm font-medium">
            Motivo principal da marcação
            <textarea
              [readOnly]="state.expiredDraft()"
              gfField
              rows="3"
              maxlength="1000"
              required
              [formControl]="state.preIntakeMainReason"
              [attr.aria-invalid]="
                state.preIntakeMainReason.touched && state.preIntakeMainReason.invalid
                  ? 'true'
                  : null
              "
              [attr.aria-describedby]="
                state.preIntakeMainReason.touched && state.preIntakeMainReason.invalid
                  ? 'pre-intake-main-reason-help pre-intake-main-reason-error'
                  : 'pre-intake-main-reason-help'
              "
            ></textarea>
            <span id="pre-intake-main-reason-help" class="text-xs font-normal text-muted"
              >Campo obrigatório.</span
            >
            @if (state.preIntakeMainReason.touched && state.preIntakeMainReason.invalid) {
              <span id="pre-intake-main-reason-error" class="text-xs font-normal text-danger"
                >Indique o motivo principal da marcação.</span
              >
            }
          </label>
          <label class="flex flex-col gap-1 text-sm font-medium">
            Alergias ou contraindicações relevantes
            <textarea
              [readOnly]="state.expiredDraft()"
              gfField
              rows="3"
              maxlength="1000"
              [formControl]="state.preIntakeAllergies"
              [attr.aria-invalid]="
                state.preIntakeAllergies.touched && state.preIntakeAllergies.invalid ? 'true' : null
              "
            ></textarea>
          </label>
          <label class="flex flex-col gap-1 text-sm font-medium">
            Medicação atual ou condições relevantes
            <textarea
              [readOnly]="state.expiredDraft()"
              gfField
              rows="3"
              maxlength="1000"
              [formControl]="state.preIntakeMedication"
              [attr.aria-invalid]="
                state.preIntakeMedication.touched && state.preIntakeMedication.invalid
                  ? 'true'
                  : null
              "
            ></textarea>
          </label>
          <label class="flex flex-col gap-1 text-sm font-medium">
            Observações para o profissional
            <textarea
              [readOnly]="state.expiredDraft()"
              gfField
              rows="4"
              maxlength="1500"
              [formControl]="state.preIntakeNotes"
              [attr.aria-invalid]="
                state.preIntakeNotes.touched && state.preIntakeNotes.invalid ? 'true' : null
              "
            ></textarea>
          </label>
          @if (!state.expiredDraft()) {
            <label class="flex min-h-11 cursor-pointer items-start gap-2 text-sm">
              <input
                id="pre-intake-consent"
                type="checkbox"
                [formControl]="state.preIntakeConsent"
                class="mt-1 size-4 accent-brand-700 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-700"
                [attr.aria-invalid]="
                  state.preIntakeConsent.touched && state.preIntakeConsent.invalid ? 'true' : null
                "
                [attr.aria-describedby]="
                  state.preIntakeConsent.touched && state.preIntakeConsent.invalid
                    ? 'pre-intake-consent-error'
                    : null
                "
              />
              <span
                >Confirmo que sou o titular ou representante legal autorizado e consinto
                expressamente o tratamento destes dados de saúde para preparação da minha marcação.
                Posso retirar este consentimento e limpar a pré-ficha a qualquer momento antes da
                incorporação clínica.</span
              >
            </label>
            @if (state.preIntakeConsent.touched && state.preIntakeConsent.invalid) {
              <p id="pre-intake-consent-error" class="m-0 text-sm text-danger" role="alert">
                Confirme o consentimento para guardar a pré-ficha.
              </p>
            }
          }
          <div class="flex flex-wrap items-center gap-2">
            @if (!state.expiredDraft()) {
              <button
                gfButton
                [variant]="requests().hasActionableProposal() ? 'secondary' : 'primary'"
                type="submit"
                [disabled]="state.preIntakeBusy()"
              >
                {{
                  state.preIntake()?.status === 'Submitted'
                    ? 'Atualizar pré-ficha'
                    : 'Guardar pré-ficha'
                }}
              </button>
              @if (state.preIntake()?.canRevoke) {
                @if (state.preIntakeConfirmRevoke()) {
                  <div
                    class="flex w-full flex-col gap-2 rounded-md border border-danger bg-danger-soft p-3"
                    role="group"
                    aria-label="Confirmar retirada do consentimento"
                  >
                    <p class="m-0 text-sm">
                      Ao retirar o consentimento, a pré-ficha é limpa de forma permanente e os dados
                      enviados não podem ser recuperados.
                    </p>
                    <div class="flex flex-wrap items-center gap-2">
                      <button
                        gfButton
                        variant="danger"
                        type="button"
                        [disabled]="state.preIntakeBusy()"
                        (click)="state.confirmRevokePreIntake()"
                      >
                        Confirmar limpeza
                      </button>
                      <button
                        gfButton
                        variant="quiet"
                        type="button"
                        [disabled]="state.preIntakeBusy()"
                        (click)="state.cancelRevokePreIntake()"
                      >
                        Cancelar
                      </button>
                    </div>
                  </div>
                } @else {
                  <button
                    gfButton
                    variant="danger"
                    type="button"
                    [disabled]="state.preIntakeBusy()"
                    (click)="state.preIntakeConfirmRevoke.set(true)"
                  >
                    Retirar consentimento e limpar pré-ficha
                  </button>
                }
              }
            }
            <button
              gfButton
              variant="quiet"
              type="button"
              [disabled]="state.preIntakeBusy()"
              (click)="state.requestClose()"
            >
              Fechar
            </button>
          </div>
        </form>
      } @else if (state.preIntakeReadOnly(); as view) {
        <dl class="m-0 flex flex-col gap-3 text-sm">
          <div>
            <dt class="font-medium text-ink">Motivo principal da marcação</dt>
            <dd class="m-0 mt-1 wrap-anywhere whitespace-pre-line">
              {{ view.mainReason }}
            </dd>
          </div>
          @if (view.allergiesOrContraindications; as allergies) {
            <div>
              <dt class="font-medium text-ink">Alergias ou contraindicações relevantes</dt>
              <dd class="m-0 mt-1 wrap-anywhere whitespace-pre-line">
                {{ allergies }}
              </dd>
            </div>
          }
          @if (view.currentMedicationOrConditions; as medication) {
            <div>
              <dt class="font-medium text-ink">Medicação atual ou condições relevantes</dt>
              <dd class="m-0 mt-1 wrap-anywhere whitespace-pre-line">
                {{ medication }}
              </dd>
            </div>
          }
          @if (view.additionalNotes; as notes) {
            <div>
              <dt class="font-medium text-ink">Observações para o profissional</dt>
              <dd class="m-0 mt-1 wrap-anywhere whitespace-pre-line">{{ notes }}</dd>
            </div>
          }
        </dl>
        <div class="flex flex-wrap items-center gap-2">
          @if (view.canRevoke) {
            @if (state.preIntakeConfirmRevoke()) {
              <div
                class="flex w-full flex-col gap-2 rounded-md border border-danger bg-danger-soft p-3"
                role="group"
                aria-label="Confirmar retirada do consentimento"
              >
                <p class="m-0 text-sm">
                  Ao retirar o consentimento, a pré-ficha é limpa de forma permanente e os dados
                  enviados não podem ser recuperados.
                </p>
                <div class="flex flex-wrap items-center gap-2">
                  <button
                    gfButton
                    variant="danger"
                    type="button"
                    [disabled]="state.preIntakeBusy()"
                    (click)="state.confirmRevokePreIntake()"
                  >
                    Confirmar limpeza
                  </button>
                  <button
                    gfButton
                    variant="quiet"
                    type="button"
                    [disabled]="state.preIntakeBusy()"
                    (click)="state.cancelRevokePreIntake()"
                  >
                    Cancelar
                  </button>
                </div>
              </div>
            } @else {
              <button
                gfButton
                variant="danger"
                type="button"
                [disabled]="state.preIntakeBusy()"
                (click)="state.preIntakeConfirmRevoke.set(true)"
              >
                Retirar consentimento e limpar pré-ficha
              </button>
            }
          }
          <button gfButton variant="quiet" type="button" (click)="state.requestClose()">
            Fechar
          </button>
        </div>
      } @else if (state.preIntake(); as view) {
        @if (!state.preIntakeNotice()) {
          <p class="m-0 text-sm text-muted">
            @if (view.status === 'Revoked') {
              Consentimento retirado e pré-ficha limpa.
            } @else {
              A pré-ficha já não está disponível para consulta.
            }
          </p>
        }
        <div class="flex flex-wrap items-center gap-2">
          <button gfButton variant="quiet" type="button" (click)="state.requestClose()">
            Fechar
          </button>
        </div>
      }
    }
    @if (state.confirmDiscard()) {
      <gf-dialog title="Descartar respostas por guardar?" (closed)="state.cancelDiscard()">
        <p class="m-0">Se fechar a pré-ficha, perde as alterações que ainda não guardou.</p>
        <div class="mt-6 flex flex-wrap justify-end gap-2">
          <button gfButton variant="secondary" (click)="state.cancelDiscard()">
            Voltar à pré-ficha
          </button>
          <button gfButton variant="danger" (click)="state.discardAndClose()">
            Descartar e fechar
          </button>
        </div>
      </gf-dialog>
    }
  `,
})
export class PatientPortalPreIntake {
  readonly preIntake = input.required<PortalPreIntakeState>();
  readonly requests = input.required<PortalRequestsState>();
  private readonly headingRef = viewChild<ElementRef<HTMLHeadingElement>>('preIntakeHeading');
  private readonly formRef = viewChild<ElementRef<HTMLFormElement>>('preIntakeForm');

  heading(): HTMLElement | undefined {
    return this.headingRef()?.nativeElement;
  }

  form(): HTMLFormElement | undefined {
    return this.formRef()?.nativeElement;
  }
}
