import { OnlineBookingTab } from './online-booking-settings-types';

export type QualityState = 'ok' | 'attention' | 'missing' | 'error';

export type QualityRetryTarget = 'equipment' | 'team';

export interface QualityFix {
  tab?: OnlineBookingTab;
  anchor?: string;
  href?: string;
}

export interface QualityItem {
  id: string;
  title: string;
  state: QualityState;
  detail: string;
  essential: boolean;
  applies: boolean;
  /** True while the underlying data is still loading; never counts as done nor as missing. */
  pending?: boolean;
  fix?: QualityFix;
  retry?: QualityRetryTarget;
}

export interface QualityService {
  id: string;
  name: string;
  description?: string | null;
}

export interface QualityEquipment {
  id: string;
  name: string;
  hasPhoto: boolean;
  hasDescription: boolean;
}

export interface QualityMember {
  id: string;
  name: string;
  hasPhoto: boolean;
}

export interface PageQualityInput {
  tagline: string;
  addressLine: string;
  postalCode: string;
  city: string;
  phone: string;
  email: string;
  openingHours: string;
  privacyNotice: string;
  showContacts: boolean;
  showTeam: boolean;
  services: readonly QualityService[];
  selectedServiceIds: ReadonlySet<string>;
  highlights: readonly string[];
  /** null while the cover photo status has not loaded yet. */
  coverPresent: boolean | null;
  /** Published machines only, or loading/error state. */
  equipment: readonly QualityEquipment[] | 'loading' | 'error';
  /** Bookable team members, or loading/error state. */
  team: readonly QualityMember[] | 'loading' | 'error';
}

export interface PageQualityResult {
  items: QualityItem[];
  essentialDone: number;
  essentialTotal: number;
  ready: boolean;
  missingEssential: QualityItem[];
}

// The stored tagline limit is 120 characters (form maxlength and API contract).
export const TAGLINE_MIN = 20;
export const TAGLINE_MAX = 120;

const STATE_LABELS: Record<QualityState, string> = {
  ok: 'OK',
  attention: 'Recomendado',
  missing: 'Em falta',
  error: 'Erro',
};

export function qualityStateLabel(state: QualityState): string {
  return STATE_LABELS[state];
}

function nonEmpty(value: string | null | undefined): boolean {
  return !!value?.trim();
}

function joinPt(parts: string[]): string {
  if (parts.length <= 1) return parts[0] ?? '';
  return `${parts.slice(0, -1).join(', ')} e ${parts[parts.length - 1]}`;
}

function capNames(names: string[], max = 3): string {
  if (names.length <= max) return names.join(', ');
  return `${names.slice(0, max).join(', ')} e mais ${names.length - max}`;
}

const STATE_ORDER: Record<QualityState, number> = { error: 0, missing: 1, attention: 2, ok: 3 };

function evaluateCover(coverPresent: boolean | null): QualityItem {
  if (coverPresent === null) {
    return {
      id: 'cover',
      title: 'Imagem de capa',
      essential: true,
      applies: true,
      state: 'attention',
      pending: true,
      detail: 'A verificar a imagem de capa…',
      fix: { tab: 'pagina-publica', anchor: 'quality-cover' },
    };
  }
  return {
    id: 'cover',
    title: 'Imagem de capa',
    essential: true,
    applies: true,
    state: coverPresent ? 'ok' : 'missing',
    pending: false,
    detail: coverPresent
      ? 'Capa 16:9 definida.'
      : 'Adicione uma imagem de capa 16:9, mínimo 1600×900 px.',
    fix: { tab: 'pagina-publica', anchor: 'quality-cover' },
  };
}

function evaluateTagline(tagline: string): QualityItem {
  const length = tagline.trim().length;
  const valid = length >= TAGLINE_MIN && length <= TAGLINE_MAX;
  const detail = valid
    ? 'Frase de apresentação definida.'
    : length === 0
      ? `Adicione uma frase de ${TAGLINE_MIN} a ${TAGLINE_MAX} caracteres.`
      : `Tem ${length} caracteres; use entre ${TAGLINE_MIN} e ${TAGLINE_MAX}.`;
  return {
    id: 'tagline',
    title: 'Frase de apresentação',
    essential: true,
    applies: true,
    state: valid ? 'ok' : 'missing',
    detail,
    fix: { tab: 'pagina-publica', anchor: 'quality-tagline' },
  };
}

function evaluateAddress(input: PageQualityInput): QualityItem {
  const missing: string[] = [];
  if (!nonEmpty(input.addressLine)) missing.push('morada');
  if (!nonEmpty(input.postalCode)) missing.push('código postal');
  if (!nonEmpty(input.city)) missing.push('localidade');
  return {
    id: 'address',
    title: 'Morada completa',
    essential: true,
    applies: input.showContacts,
    state: missing.length === 0 ? 'ok' : 'missing',
    detail:
      missing.length === 0
        ? 'Morada, código postal e localidade definidos.'
        : `Falta ${joinPt(missing)}.`,
    fix: { tab: 'pagina-publica', anchor: 'quality-address' },
  };
}

function evaluateContact(input: PageQualityInput): QualityItem {
  const hasContact = nonEmpty(input.phone) || nonEmpty(input.email);
  return {
    id: 'contact',
    title: 'Telefone ou email público',
    essential: true,
    applies: input.showContacts,
    state: hasContact ? 'ok' : 'missing',
    detail: hasContact ? 'Contacto público definido.' : 'Indique um telefone ou um email público.',
    fix: { tab: 'pagina-publica', anchor: 'quality-phone' },
  };
}

function evaluateOpeningHours(input: PageQualityInput): QualityItem {
  const hasHours = nonEmpty(input.openingHours);
  return {
    id: 'hours',
    title: 'Horário de funcionamento',
    essential: true,
    applies: input.showContacts,
    state: hasHours ? 'ok' : 'missing',
    detail: hasHours ? 'Horário de funcionamento definido.' : 'Indique o horário de funcionamento.',
    fix: { tab: 'pagina-publica', anchor: 'quality-opening-hours' },
  };
}

function evaluatePrivacyNotice(privacyNotice: string): QualityItem {
  const hasNotice = nonEmpty(privacyNotice);
  return {
    id: 'privacy',
    title: 'Aviso de privacidade',
    essential: true,
    applies: true,
    state: hasNotice ? 'ok' : 'missing',
    detail: hasNotice
      ? 'Aviso de privacidade preenchido.'
      : 'Preencha o aviso de privacidade em «Regras e privacidade».',
    fix: { tab: 'marcacao', anchor: 'quality-privacy' },
  };
}

function evaluateServices(
  services: readonly QualityService[],
  selectedServiceIds: ReadonlySet<string>,
): QualityItem {
  const selected = services.filter((service) => selectedServiceIds.has(service.id));
  const described = selected.filter((service) => nonEmpty(service.description));
  const undescribed = selected.filter((service) => !nonEmpty(service.description));

  if (selected.length === 0) {
    return {
      id: 'services',
      title: 'Serviço online com descrição',
      essential: true,
      applies: true,
      state: 'missing',
      detail: 'Selecione pelo menos um serviço online.',
      fix: { tab: 'servicos-equipa', anchor: 'quality-services' },
    };
  }
  if (described.length === 0) {
    return {
      id: 'services',
      title: 'Serviço online com descrição',
      essential: true,
      applies: true,
      state: 'missing',
      detail: 'Nenhum serviço online tem descrição.',
      fix: { href: '/configuracao' },
    };
  }
  const missingSuffix =
    undescribed.length > 0 ? ` Sem descrição: ${capNames(undescribed.map((s) => s.name))}.` : '';
  return {
    id: 'services',
    title: 'Serviço online com descrição',
    essential: true,
    applies: true,
    state: undescribed.length > 0 ? 'attention' : 'ok',
    detail: `${described.length} de ${selected.length} serviço(s) online com descrição.${missingSuffix}`,
    fix: { href: '/configuracao' },
  };
}

// Equipment is evaluated only over published machines; an empty list means the section adds nothing.
function evaluateEquipment(equipment: PageQualityInput['equipment']): QualityItem {
  const base = {
    id: 'equipment',
    title: 'Equipamentos com fotografia e descrição',
    essential: true,
  };
  if (equipment === 'loading') {
    return {
      ...base,
      applies: true,
      state: 'attention',
      pending: true,
      detail: 'A verificar os equipamentos…',
      fix: { href: '/equipamentos' },
    };
  }
  if (equipment === 'error') {
    return {
      ...base,
      applies: true,
      state: 'error',
      detail: 'Não foi possível verificar os equipamentos.',
      retry: 'equipment',
    };
  }
  if (equipment.length === 0) {
    return {
      ...base,
      applies: false,
      state: 'ok',
      detail: 'Sem equipamentos publicados na página.',
      fix: { href: '/equipamentos' },
    };
  }
  const bare = equipment.every((item) => !item.hasPhoto && !item.hasDescription);
  const photoGaps = equipment.filter((item) => !item.hasPhoto).map((item) => item.name);
  const descriptionGaps = equipment.filter((item) => !item.hasDescription).map((item) => item.name);
  const detailParts: string[] = [];
  if (photoGaps.length) detailParts.push(`sem fotografia: ${capNames(photoGaps)}`);
  if (descriptionGaps.length)
    detailParts.push(`sem descrição pública: ${capNames(descriptionGaps)}`);
  const hasGaps = detailParts.length > 0;
  return {
    ...base,
    applies: true,
    state: bare ? 'missing' : hasGaps ? 'attention' : 'ok',
    detail: hasGaps
      ? `A rever — ${joinPt(detailParts)}.`
      : 'Todos com fotografia e descrição pública.',
    fix: { href: '/equipamentos' },
  };
}

function evaluateTeam(showTeam: boolean, team: PageQualityInput['team']): QualityItem {
  const base = {
    id: 'team',
    title: 'Fotografia da equipa',
    essential: false,
  };
  const fix: QualityFix = { tab: 'servicos-equipa', anchor: 'quality-team' };
  if (!showTeam) {
    return {
      ...base,
      applies: false,
      state: 'ok',
      detail: 'Secção de equipa oculta na página.',
      fix,
    };
  }
  if (team === 'loading') {
    return {
      ...base,
      applies: true,
      state: 'attention',
      pending: true,
      detail: 'A verificar as fotografias…',
      fix,
    };
  }
  if (team === 'error') {
    return {
      ...base,
      applies: true,
      state: 'error',
      detail: 'Não foi possível verificar a equipa.',
      retry: 'team',
    };
  }
  if (team.length === 0) {
    return {
      ...base,
      applies: false,
      state: 'ok',
      detail: 'Sem profissionais publicados na página.',
      fix,
    };
  }
  const missing = team.filter((member) => !member.hasPhoto).map((member) => member.name);
  return {
    ...base,
    applies: true,
    state: missing.length === 0 ? 'ok' : 'attention',
    detail:
      missing.length === 0
        ? 'Todos os profissionais com fotografia.'
        : `Sem fotografia: ${capNames(missing)}.`,
    fix,
  };
}

function evaluateHighlights(highlights: readonly string[]): QualityItem {
  const count = highlights.length;
  return {
    id: 'highlights',
    title: 'Destaques do gabinete',
    essential: false,
    applies: true,
    state: count > 0 ? 'ok' : 'attention',
    detail: count > 0 ? `${count} de 6 destaques.` : 'Adicione até 6 destaques à página.',
    fix: { tab: 'pagina-publica', anchor: 'quality-highlights' },
  };
}

function summarizePageQuality(items: QualityItem[]): PageQualityResult {
  // Checklist order: errors and missing items first, «não se aplica» last.
  items.sort(
    (a, b) => (a.applies ? STATE_ORDER[a.state] : 3) - (b.applies ? STATE_ORDER[b.state] : 3),
  );
  const essentials = items.filter((item) => item.applies && item.essential);
  // «Em falta» blocks readiness; «Recomendado» warns without blocking once data is loaded.
  const isDone = (item: QualityItem) =>
    item.state === 'ok' || (item.state === 'attention' && !item.pending);
  const essentialDone = essentials.filter(isDone).length;
  const missingEssential = essentials.filter((item) => item.state === 'missing');
  return {
    items,
    essentialDone,
    essentialTotal: essentials.length,
    ready: essentials.length > 0 && essentialDone === essentials.length,
    missingEssential,
  };
}

export function computePageQuality(input: PageQualityInput): PageQualityResult {
  const items: QualityItem[] = [
    evaluateCover(input.coverPresent),
    evaluateTagline(input.tagline),
    evaluateAddress(input),
    evaluateContact(input),
    evaluateOpeningHours(input),
    evaluatePrivacyNotice(input.privacyNotice),
    evaluateServices(input.services, input.selectedServiceIds),
    evaluateEquipment(input.equipment),
    evaluateTeam(input.showTeam, input.team),
    evaluateHighlights(input.highlights),
  ];
  return summarizePageQuality(items);
}
