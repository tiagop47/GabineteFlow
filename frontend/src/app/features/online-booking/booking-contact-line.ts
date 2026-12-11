import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { toObservable, toSignal } from '@angular/core/rxjs-interop';
import { catchError, map, of, switchMap } from 'rxjs';
import { UiButton } from '../../shared/ui/primitives';
import { OnlineBookingApi } from './online-booking-api';
import { sanitizeTelHref } from './public-presentation';

@Component({
  selector: 'gf-booking-contact-line',
  imports: [UiButton],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @let profile = publicContact();
    @let name = clinicName() || profile?.clinicName || 'o estabelecimento';
    <p class="m-0 text-sm wrap-anywhere text-muted">
      Para cancelar ou alterar, contacte
      @if (profile?.tel; as tel) {
        <a gfButton variant="quiet" [href]="tel">{{ name }}</a>
      } @else {
        <span>{{ name }}</span>
      }
    </p>
  `,
})
export class BookingContactLine {
  readonly slug = input.required<string>();
  readonly clinicName = input<string | null>(null);
  private readonly api = inject(OnlineBookingApi);
  private readonly contact = toSignal(
    toObservable(this.slug).pipe(
      switchMap((slug) =>
        this.api.home(slug).pipe(
          map((profile) => ({
            slug,
            clinicName: profile.clinicName,
            tel: sanitizeTelHref(profile.contacts?.phone),
          })),
          catchError(() => of(null)),
        ),
      ),
    ),
  );
  protected readonly publicContact = computed(() => {
    const contact = this.contact();
    return contact?.slug === this.slug() ? contact : null;
  });
}
