import {
  ChangeDetectionStrategy,
  Component,
  effect,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { AbstractControl, FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { Session } from '../core/auth';
import { errorMessage } from '../core/errors';
import { TeamApi } from '../core/team-api';
import { Dialog } from '../shared/dialog';
import { UiAlert, UiButton, UiField } from '../shared/ui/primitives';

const PIN_PATTERN = /^[0-9]{4,8}$/;

const pinMatches = (group: AbstractControl) => {
  const pin = group.get('pin')?.value;
  const confirmation = group.get('confirmation')?.value;
  return pin && confirmation && pin !== confirmation ? { mismatch: true } : null;
};

let nextInstanceId = 0;

/**
 * Tablet signing exit PIN management section with set/change and remove confirmation dialogs.
 * Never invents whether a PIN exists on the server because the API intentionally does not expose it.
 */
@Component({
  selector: 'gf-staff-pin-section',
  imports: [ReactiveFormsModule, Dialog, UiAlert, UiButton, UiField],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="mt-6 border-t border-line pt-5" [attr.aria-labelledby]="headingId">
      @if (headingLevel() === 2) {
        <h2 [id]="headingId" class="m-0 text-lg font-semibold text-ink">
          PIN do tablet de assinatura
        </h2>
      } @else {
        <h3 [id]="headingId" class="m-0 text-base font-semibold text-ink">
          PIN do tablet de assinatura
        </h3>
      }
      @if (canSetPin()) {
        <p class="mt-1 mb-0 text-sm text-muted">
          Defina um PIN de 4 a 8 algarismos para sair do modo assinatura.
        </p>
      }
      @if (statusMessage(); as message) {
        <gf-alert tone="success" class="mt-3">{{ message }}</gf-alert>
      }
      <div class="mt-4 flex flex-wrap gap-3">
        <button
          gfButton
          variant="secondary"
          type="button"
          [disabled]="!canSetPin() || disabled() || busy()"
          (click)="openSetDialog()"
        >
          Definir / alterar PIN
        </button>
        <button
          gfButton
          variant="danger"
          type="button"
          [disabled]="disabled() || busy()"
          (click)="openRemoveDialog()"
        >
          Remover PIN
        </button>
      </div>
    </section>

    @if (setDialogOpen()) {
      <gf-dialog title="Definir / alterar PIN" [busy]="busy()" (closed)="closeSetDialog()">
        <form [formGroup]="form" (ngSubmit)="submitPin()" class="grid gap-4">
          @if (memberName(); as name) {
            <p class="m-0 text-sm text-muted">
              Defina um PIN de 4 a 8 algarismos para <strong>{{ name }}</strong> sair do modo
              assinatura no tablet.
            </p>
          } @else {
            <p class="m-0 text-sm text-muted">
              Defina um PIN de 4 a 8 algarismos para sair do modo assinatura no tablet.
            </p>
          }

          @let pinInvalid = form.controls.pin.touched && form.controls.pin.invalid;
          @let confirmInvalid =
            form.controls.confirmation.touched &&
            (form.controls.confirmation.invalid || form.hasError('mismatch'));

          <div class="grid gap-1.5">
            <label [for]="pinInputId" class="text-sm font-medium text-ink">PIN</label>
            <input
              [id]="pinInputId"
              gfField
              type="password"
              inputmode="numeric"
              autocomplete="off"
              formControlName="pin"
              minlength="4"
              maxlength="8"
              required
              [attr.aria-invalid]="pinInvalid || null"
              [attr.aria-describedby]="pinRulesId + (pinInvalid ? ' ' + pinErrorId : '')"
            />
            <p [id]="pinRulesId" class="m-0 text-xs text-muted">4 a 8 algarismos.</p>
            @if (pinInvalid) {
              <p [id]="pinErrorId" class="m-0 text-sm text-danger" role="alert">
                {{ pinError() }}
              </p>
            }
          </div>

          <div class="grid gap-1.5">
            <label [for]="confirmInputId" class="text-sm font-medium text-ink">Confirmar PIN</label>
            <input
              [id]="confirmInputId"
              gfField
              type="password"
              inputmode="numeric"
              autocomplete="off"
              formControlName="confirmation"
              minlength="4"
              maxlength="8"
              required
              [attr.aria-invalid]="confirmInvalid || null"
              [attr.aria-describedby]="confirmInvalid ? confirmErrorId : null"
            />
            @if (confirmInvalid) {
              <p [id]="confirmErrorId" class="m-0 text-sm text-danger" role="alert">
                {{ confirmationError() }}
              </p>
            }
          </div>

          @if (dialogError(); as failure) {
            <gf-alert tone="danger">{{ failure }}</gf-alert>
          }

          <div class="mt-2 flex flex-wrap justify-end gap-3">
            <button
              gfButton
              variant="secondary"
              type="button"
              [disabled]="busy()"
              (click)="closeSetDialog()"
            >
              Cancelar
            </button>
            <button
              gfButton
              variant="primary"
              type="submit"
              [disabled]="!canSetPin() || busy()"
              [attr.aria-busy]="busy() ? 'true' : null"
            >
              {{ busy() ? 'A guardar…' : 'Guardar PIN' }}
            </button>
          </div>
        </form>
      </gf-dialog>
    }

    @if (removeDialogOpen()) {
      <gf-dialog title="Remover PIN" [busy]="busy()" (closed)="closeRemoveDialog()">
        <div class="grid gap-4">
          @if (memberName(); as name) {
            <p class="m-0 text-sm text-ink">
              Remover o PIN do tablet de assinatura de <strong>{{ name }}</strong
              >? Esta pessoa deixará de poder sair do modo assinatura até definir um novo PIN.
            </p>
          } @else {
            <p class="m-0 text-sm text-ink">
              Remover o seu PIN do tablet de assinatura? Deixará de poder sair do modo assinatura
              até definir um novo PIN.
            </p>
          }

          @if (dialogError(); as failure) {
            <gf-alert tone="danger">{{ failure }}</gf-alert>
          }

          <div class="mt-2 flex flex-wrap justify-end gap-3">
            <button
              gfButton
              variant="secondary"
              type="button"
              [disabled]="busy()"
              (click)="closeRemoveDialog()"
            >
              Cancelar
            </button>
            <button
              gfButton
              variant="danger"
              type="button"
              [disabled]="busy()"
              [attr.aria-busy]="busy() ? 'true' : null"
              (click)="confirmRemove()"
            >
              {{ busy() ? 'A remover…' : 'Remover PIN' }}
            </button>
          </div>
        </div>
      </gf-dialog>
    }
  `,
})
export class StaffPinSection {
  private readonly api = inject(TeamApi);
  private readonly session = inject(Session);
  private readonly instanceId = ++nextInstanceId;

  readonly staffMemberId = input.required<string>();
  readonly memberName = input<string | null>(null);
  readonly headingLevel = input<2 | 3>(3);
  readonly canSetPin = input(true);
  readonly disabled = input(false);
  readonly pinChanged = output<boolean>();

  protected readonly headingId = `staff-pin-heading-${this.instanceId}`;
  protected readonly pinInputId = `staff-pin-input-${this.instanceId}`;
  protected readonly pinRulesId = `staff-pin-rules-${this.instanceId}`;
  protected readonly pinErrorId = `staff-pin-error-${this.instanceId}`;
  protected readonly confirmInputId = `staff-pin-confirm-${this.instanceId}`;
  protected readonly confirmErrorId = `staff-pin-confirm-error-${this.instanceId}`;

  protected readonly setDialogOpen = signal(false);
  protected readonly removeDialogOpen = signal(false);
  protected readonly busy = signal(false);
  protected readonly dialogError = signal('');
  protected readonly statusMessage = signal('');

  hasUnsavedChanges(): boolean {
    return this.form.dirty;
  }

  protected readonly form = inject(FormBuilder).nonNullable.group(
    {
      pin: ['', [Validators.required, Validators.pattern(PIN_PATTERN)]],
      confirmation: ['', [Validators.required]],
    },
    { validators: pinMatches },
  );

  constructor() {
    effect(() => {
      // Clear transient UI state whenever the target staff member changes.
      this.staffMemberId();
      this.setDialogOpen.set(false);
      this.removeDialogOpen.set(false);
      this.dialogError.set('');
      this.statusMessage.set('');
      this.form.reset();
    });
  }

  protected openSetDialog(): void {
    if (!this.canSetPin() || this.disabled() || this.busy()) return;
    this.dialogError.set('');
    this.statusMessage.set('');
    this.form.reset({ pin: '', confirmation: '' });
    this.setDialogOpen.set(true);
  }

  protected closeSetDialog(): void {
    if (this.busy()) return;
    this.setDialogOpen.set(false);
    this.dialogError.set('');
    this.form.reset({ pin: '', confirmation: '' });
  }

  protected openRemoveDialog(): void {
    if (this.disabled() || this.busy()) return;
    this.dialogError.set('');
    this.statusMessage.set('');
    this.removeDialogOpen.set(true);
  }

  protected closeRemoveDialog(): void {
    if (this.busy()) return;
    this.removeDialogOpen.set(false);
    this.dialogError.set('');
  }

  protected pinError(): string {
    if (this.form.controls.pin.hasError('required')) {
      return 'Indique o PIN.';
    }
    return 'O PIN deve ter entre 4 e 8 algarismos.';
  }

  protected confirmationError(): string {
    if (this.form.controls.confirmation.hasError('required')) {
      return 'Confirme o PIN.';
    }
    if (this.form.hasError('mismatch')) {
      return 'Os PINs não coincidem.';
    }
    return '';
  }

  protected async submitPin(): Promise<void> {
    if (!this.canSetPin() || this.busy()) return;
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const targetId = this.staffMemberId();
    const { pin } = this.form.getRawValue();
    this.busy.set(true);
    this.dialogError.set('');
    try {
      await firstValueFrom(this.api.setPin(targetId, pin));
      if (targetId === this.session.user()?.staffMemberId) {
        this.session.user.update((u) => (u ? { ...u, hasSigningPin: true } : u));
      }
      this.pinChanged.emit(true);
      this.setDialogOpen.set(false);
      this.form.reset({ pin: '', confirmation: '' });
      const name = this.memberName();
      this.statusMessage.set(name ? `PIN de ${name} guardado.` : 'PIN guardado.');
    } catch (error) {
      this.dialogError.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  protected async confirmRemove(): Promise<void> {
    if (this.busy()) return;
    const targetId = this.staffMemberId();
    this.busy.set(true);
    this.dialogError.set('');
    try {
      await firstValueFrom(this.api.removePin(targetId));
      if (targetId === this.session.user()?.staffMemberId) {
        this.session.user.update((u) => (u ? { ...u, hasSigningPin: false } : u));
      }
      this.pinChanged.emit(false);
      this.removeDialogOpen.set(false);
      const name = this.memberName();
      this.statusMessage.set(name ? `PIN de ${name} removido.` : 'PIN removido.');
    } catch (error) {
      this.dialogError.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
