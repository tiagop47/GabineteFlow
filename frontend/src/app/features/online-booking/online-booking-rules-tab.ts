import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { ReactiveFormsModule } from '@angular/forms';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { OnlineBookingSettingsForm } from './online-booking-settings-types';

type ValidatedRuleField = 'slug' | 'minNoticeHours' | 'maxDaysAhead' | 'privacyNotice';

/** Tab 1: Booking activation, slug, notice/window rules, intro preview and privacy notice. */
@Component({
  selector: 'gf-online-booking-rules-tab',
  imports: [ReactiveFormsModule, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './online-booking-rules-tab.html',
})
export class OnlineBookingRulesTab {
  readonly form = input.required<OnlineBookingSettingsForm>();
  readonly origin = input.required<string>();
  readonly preIntakeBlocked = input.required<boolean>();
  readonly activationBlocked = input.required<boolean>();
  readonly settingsLoaded = input.required<boolean>();
  readonly servicesDirty = input.required<boolean>();
  readonly saving = input.required<boolean>();
  readonly saveDisabled = input.required<boolean>();
  readonly showFeedback = input.required<boolean>();
  readonly error = input<string | null>(null);
  readonly settingsStale = input.required<boolean>();
  readonly notice = input<string | null>(null);

  readonly saveRequested = output<void>();
  readonly reloadRequested = output<void>();
  readonly openTeamTab = output<void>();

  protected fieldError(name: ValidatedRuleField): string | null {
    const control = this.form().controls[name];
    if (!control.touched || !control.invalid) return null;
    if (name === 'slug') {
      return control.hasError('required')
        ? 'Indique um endereço para a página de marcação.'
        : 'Use entre 3 e 60 caracteres: letras minúsculas, números e hífenes, começando e terminando com letra ou número.';
    }
    if (name === 'minNoticeHours') {
      return control.hasError('required')
        ? 'Indique a antecedência mínima em horas.'
        : 'Indique um valor entre 0 e 168 horas.';
    }
    if (name === 'maxDaysAhead') {
      return control.hasError('required')
        ? 'Indique o número máximo de dias de antecedência.'
        : 'Indique um valor entre 1 e 180 dias.';
    }
    return 'O aviso de privacidade pode ter no máximo 6000 caracteres.';
  }

  protected isInvalid(name: ValidatedRuleField): boolean {
    const control = this.form().controls[name];
    return control.touched && control.invalid;
  }

  protected describedBy(helpId: string, errorId: string, name: ValidatedRuleField): string {
    return this.isInvalid(name) ? `${helpId} ${errorId}` : helpId;
  }
}
