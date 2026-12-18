import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { ReactiveFormsModule } from '@angular/forms';
import { LoadError } from '../../shared/load-error';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { OnlineBookingCoverPhoto } from './online-booking-cover-photo';
import { OnlineBookingQrCodes } from './online-booking-qr-codes';
import { PublicProfileForm } from './online-booking-settings-types';

/** Tab 3: Public clinic homepage visibility, sections, identity, contacts and highlights. */
@Component({
  selector: 'gf-online-booking-public-profile-tab',
  imports: [
    ReactiveFormsModule,
    LoadError,
    OnlineBookingCoverPhoto,
    OnlineBookingQrCodes,
    ...UI_PRIMITIVES,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './online-booking-public-profile-tab.html',
})
export class OnlineBookingPublicProfileTab {
  readonly form = input.required<PublicProfileForm>();
  readonly slug = input<string | null>(null);
  readonly clinicName = input.required<string>();
  readonly publicHomePath = input.required<string>();
  readonly hasPublicAddress = input.required<boolean>();
  readonly savedIntro = input.required<string>();
  readonly savedPagePublished = input<boolean | null>(null);
  readonly highlights = input.required<readonly string[]>();
  readonly newHighlight = input.required<string>();
  readonly highlightError = input<string | null>(null);
  readonly profileLoading = input.required<boolean>();
  readonly profileLoaded = input.required<boolean>();
  readonly profileSaving = input.required<boolean>();
  readonly profileSaveDisabled = input.required<boolean>();
  readonly profileError = input<string | null>(null);
  readonly profileNotice = input<string | null>(null);
  readonly profileStale = input.required<boolean>();

  readonly saveRequested = output<void>();
  readonly reloadRequested = output<void>();
  readonly highlightInputChanged = output<string>();
  readonly addHighlightRequested = output<void>();
  readonly removeHighlightRequested = output<number>();
  readonly openRulesTab = output<void>();
  readonly coverPhotoChanged = output<boolean>();

  protected onHighlightInput(event: Event): void {
    const target = event.target as HTMLInputElement | null;
    this.highlightInputChanged.emit(target?.value ?? '');
  }
}
