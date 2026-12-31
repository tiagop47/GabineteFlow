import { FormControl, FormGroup } from '@angular/forms';

export type OnlineBookingTab = 'marcacao' | 'servicos-equipa' | 'pagina-publica' | 'novidades';

export interface OnlineBookingTabMeta {
  readonly id: OnlineBookingTab;
  readonly label: string;
}

export const DEFAULT_ONLINE_BOOKING_TAB: OnlineBookingTab = 'marcacao';

export const NEWER_EDITS_NOTICE = 'Guardado. Há alterações mais recentes por guardar.';

export const ONLINE_BOOKING_TABS: readonly OnlineBookingTabMeta[] = [
  { id: 'marcacao', label: 'Regras e privacidade' },
  { id: 'servicos-equipa', label: 'Serviços e equipa' },
  { id: 'pagina-publica', label: 'Página pública' },
  { id: 'novidades', label: 'Novidades' },
];

export function parseOnlineBookingTab(value: string | null | undefined): OnlineBookingTab {
  if (
    value === 'marcacao' ||
    value === 'servicos-equipa' ||
    value === 'pagina-publica' ||
    value === 'novidades'
  ) {
    return value;
  }
  return DEFAULT_ONLINE_BOOKING_TAB;
}

export type PagePublishedMode = 'auto' | 'published' | 'hidden';

export type OnlineBookingSettingsForm = FormGroup<{
  enabled: FormControl<boolean>;
  slug: FormControl<string>;
  minNoticeHours: FormControl<number>;
  maxDaysAhead: FormControl<number>;
  intro: FormControl<string>;
  privacyNotice: FormControl<string>;
  preIntakeEnabled: FormControl<boolean>;
}>;

export type PublicProfileForm = FormGroup<{
  tagline: FormControl<string>;
  about: FormControl<string>;
  addressLine: FormControl<string>;
  postalCode: FormControl<string>;
  city: FormControl<string>;
  phone: FormControl<string>;
  email: FormControl<string>;
  openingHours: FormControl<string>;
  showServices: FormControl<boolean>;
  showTeam: FormControl<boolean>;
  showEquipment: FormControl<boolean>;
  showContacts: FormControl<boolean>;
  showPrices: FormControl<boolean>;
  pagePublishedMode: FormControl<PagePublishedMode>;
}>;

export interface HeaderStatusBadge {
  readonly label: string;
  readonly tone: 'neutral' | 'success' | 'warning' | 'danger' | 'info';
}

export interface QuickPublicLink {
  readonly label: string;
  readonly href: string;
  readonly displayUrl: string;
  readonly copyUrl: string;
}
