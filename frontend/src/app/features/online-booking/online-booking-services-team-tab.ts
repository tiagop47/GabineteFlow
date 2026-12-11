import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { Practitioner, Service } from '../../core/models';
import { AvailabilityEditor } from '../availability/availability-editor';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { OnlineBookingReadiness } from './online-booking-api';

/** Tab 2: Online services selection and team availability/photo actions. */
@Component({
  selector: 'gf-online-booking-services-team-tab',
  imports: [AvailabilityEditor, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './online-booking-services-team-tab.html',
})
export class OnlineBookingServicesTeamTab {
  readonly services = input.required<readonly Service[]>();
  readonly selectedServiceIds = input.required<ReadonlySet<string>>();
  readonly readinessState = input.required<'loading' | 'loaded' | 'error'>();
  readonly readiness = input<OnlineBookingReadiness | null>(null);
  readonly editingPractitioner = input<Practitioner | null>(null);
  readonly settingsLoaded = input.required<boolean>();
  readonly saving = input.required<boolean>();
  readonly saveDisabled = input.required<boolean>();
  readonly settingsInvalid = input.required<boolean>();
  readonly activationBlocked = input.required<boolean>();
  readonly showFeedback = input.required<boolean>();
  readonly error = input<string | null>(null);
  readonly settingsStale = input.required<boolean>();
  readonly notice = input<string | null>(null);

  readonly serviceToggled = output<string>();
  readonly saveRequested = output<void>();
  readonly reloadSettingsRequested = output<void>();
  readonly editHoursRequested = output<{ id: string; name: string }>();
  readonly editPhotoRequested = output<{ id: string; name: string }>();
  readonly refreshReadinessRequested = output<void>();
  readonly closeAvailabilityEditor = output<void>();
  readonly openRulesTab = output<void>();

  protected readonly selectedVisibleCount = computed(() => {
    const selected = this.selectedServiceIds();
    return this.services().reduce(
      (count, service) => count + (selected.has(service.id) ? 1 : 0),
      0,
    );
  });
}
