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

export function computePageQuality(input: PageQualityInput): PageQualityResult {
  const items: QualityItem[] = [];
  const contactsVisible = input.showContacts;

  const taglineLength = input.tagline.trim().length;
  items.push({
    id: 'cover',
    title: 'Imagem de capa',
    essential: true,
    applies: true,
    state: input.coverPresent === null ? 'attention' : input.coverPresent ? 'ok' : 'missing',
    pending: input.coverPresent === null,
    detail:
      input.coverPresent === null
        ? 'A verificar a imagem de capa…'
        : input.coverPresent
          ? 'Capa 16:9 definida.'
          : 'Adicione uma imagem de capa 16:9, mínimo 1600×900 px.',
    fix: { tab: 'pagina-publica', anchor: 'quality-cover' },
  });

  items.push({
    id: 'tagline',
    title: 'Frase de apresentação',
    essential: true,
    applies: true,
    state: taglineLength >= TAGLINE_MIN && taglineLength <= TAGLINE_MAX ? 'ok' : 'missing',
    detail:
      taglineLength >= TAGLINE_MIN && taglineLength <= TAGLINE_MAX
        ? 'Frase de apresentação definida.'
        : taglineLength === 0
          ? `Adicione uma frase de ${TAGLINE_MIN} a ${TAGLINE_MAX} caracteres.`
          : `Tem ${taglineLength} caracteres; use entre ${TAGLINE_MIN} e ${TAGLINE_MAX}.`,
    fix: { tab: 'pagina-publica', anchor: 'quality-tagline' },
  });

  const addressParts: string[] = [];
  if (!nonEmpty(input.addressLine)) addressParts.push('morada');
  if (!nonEmpty(input.postalCode)) addressParts.push('código postal');
  if (!nonEmpty(input.city)) addressParts.push('localidade');
  items.push({
    id: 'address',
    title: 'Morada completa',
    essential: true,
    applies: contactsVisible,
    state: addressParts.length === 0 ? 'ok' : 'missing',
    detail:
      addressParts.length === 0
        ? 'Morada, código postal e localidade definidos.'
        : `Falta ${joinPt(addressParts)}.`,
    fix: { tab: 'pagina-publica', anchor: 'quality-address' },
  });

  const hasContact = nonEmpty(input.phone) || nonEmpty(input.email);
  items.push({
    id: 'contact',
    title: 'Telefone ou email público',
    essential: true,
    applies: contactsVisible,
    state: hasContact ? 'ok' : 'missing',
    detail: hasContact ? 'Contacto público definido.' : 'Indique um telefone ou um email público.',
    fix: { tab: 'pagina-publica', anchor: 'quality-phone' },
  });

  const hasHours = nonEmpty(input.openingHours);
  items.push({
    id: 'hours',
    title: 'Horário de funcionamento',
    essential: true,
    applies: contactsVisible,
    state: hasHours ? 'ok' : 'missing',
    detail: hasHours ? 'Horário de funcionamento definido.' : 'Indique o horário de funcionamento.',
    fix: { tab: 'pagina-publica', anchor: 'quality-opening-hours' },
  });

  const hasNotice = nonEmpty(input.privacyNotice);
  items.push({
    id: 'privacy',
    title: 'Aviso de privacidade',
    essential: true,
    applies: true,
    state: hasNotice ? 'ok' : 'missing',
    detail: hasNotice
      ? 'Aviso de privacidade preenchido.'
      : 'Preencha o aviso de privacidade em «Regras e privacidade».',
    fix: { tab: 'marcacao', anchor: 'quality-privacy' },
  });

  const selected = input.services.filter((service) => input.selectedServiceIds.has(service.id));
  const described = selected.filter((service) => nonEmpty(service.description));
  const undescribed = selected.filter((service) => !nonEmpty(service.description));
  let servicesDetail: string;
  let servicesFix: QualityFix | undefined;
  if (selected.length === 0) {
    servicesDetail = 'Selecione pelo menos um serviço online.';
    servicesFix = { tab: 'servicos-equipa', anchor: 'quality-services' };
  } else if (described.length === 0) {
    servicesDetail = 'Nenhum serviço online tem descrição.';
    servicesFix = { href: '/configuracao' };
  } else {
    servicesDetail = `${described.length} de ${selected.length} serviço(s) online com descrição.`;
    servicesFix = { href: '/configuracao' };
    if (undescribed.length > 0) {
      servicesDetail += ` Sem descrição: ${capNames(undescribed.map((s) => s.name))}.`;
    }
  }
  items.push({
    id: 'services',
    title: 'Serviço online com descrição',
    essential: true,
    applies: true,
    state:
      selected.length === 0 || described.length === 0
        ? 'missing'
        : undescribed.length > 0
          ? 'attention'
          : 'ok',
    detail: servicesDetail,
    fix: servicesFix,
  });

  // Equipment is evaluated only over published machines; an empty list means the section adds nothing.
  if (input.equipment === 'loading') {
    items.push({
      id: 'equipment',
      title: 'Equipamentos com fotografia e descrição',
      essential: true,
      applies: true,
      state: 'attention',
      pending: true,
      detail: 'A verificar os equipamentos…',
      fix: { href: '/equipamentos' },
    });
  } else if (input.equipment === 'error') {
    items.push({
      id: 'equipment',
      title: 'Equipamentos com fotografia e descrição',
      essential: true,
      applies: true,
      state: 'error',
      detail: 'Não foi possível verificar os equipamentos.',
      retry: 'equipment',
    });
  } else if (input.equipment.length === 0) {
    items.push({
      id: 'equipment',
      title: 'Equipamentos com fotografia e descrição',
      essential: true,
      applies: false,
      state: 'ok',
      detail: 'Sem equipamentos publicados na página.',
      fix: { href: '/equipamentos' },
    });
  } else {
    const gaps = input.equipment.map((item) => ({
      ...item,
      missingPhoto: !item.hasPhoto,
      missingDescription: !item.hasDescription,
    }));
    const bare = gaps.every((item) => item.missingPhoto && item.missingDescription);
    const photoGaps = gaps.filter((item) => item.missingPhoto).map((item) => item.name);
    const descriptionGaps = gaps.filter((item) => item.missingDescription).map((item) => item.name);
    const detailParts: string[] = [];
    if (photoGaps.length) detailParts.push(`sem fotografia: ${capNames(photoGaps)}`);
    if (descriptionGaps.length)
      detailParts.push(`sem descrição pública: ${capNames(descriptionGaps)}`);
    items.push({
      id: 'equipment',
      title: 'Equipamentos com fotografia e descrição',
      essential: true,
      applies: true,
      state: bare ? 'missing' : photoGaps.length || descriptionGaps.length ? 'attention' : 'ok',
      detail:
        photoGaps.length === 0 && descriptionGaps.length === 0
          ? 'Todos com fotografia e descrição pública.'
          : `A rever — ${joinPt(detailParts)}.`,
      fix: { href: '/equipamentos' },
    });
  }

  if (!input.showTeam) {
    items.push({
      id: 'team',
      title: 'Fotografia da equipa',
      essential: false,
      applies: false,
      state: 'ok',
      detail: 'Secção de equipa oculta na página.',
      fix: { tab: 'servicos-equipa', anchor: 'quality-team' },
    });
  } else if (input.team === 'loading') {
    items.push({
      id: 'team',
      title: 'Fotografia da equipa',
      essential: false,
      applies: true,
      state: 'attention',
      pending: true,
      detail: 'A verificar as fotografias…',
      fix: { tab: 'servicos-equipa', anchor: 'quality-team' },
    });
  } else if (input.team === 'error') {
    items.push({
      id: 'team',
      title: 'Fotografia da equipa',
      essential: false,
      applies: true,
      state: 'error',
      detail: 'Não foi possível verificar a equipa.',
      retry: 'team',
    });
  } else if (input.team.length === 0) {
    items.push({
      id: 'team',
      title: 'Fotografia da equipa',
      essential: false,
      applies: false,
      state: 'ok',
      detail: 'Sem profissionais publicados na página.',
      fix: { tab: 'servicos-equipa', anchor: 'quality-team' },
    });
  } else {
    const missing = input.team.filter((member) => !member.hasPhoto).map((member) => member.name);
    items.push({
      id: 'team',
      title: 'Fotografia da equipa',
      essential: false,
      applies: true,
      state: missing.length === 0 ? 'ok' : 'attention',
      detail:
        missing.length === 0
          ? 'Todos os profissionais com fotografia.'
          : `Sem fotografia: ${capNames(missing)}.`,
      fix: { tab: 'servicos-equipa', anchor: 'quality-team' },
    });
  }

  const highlightCount = input.highlights.length;
  items.push({
    id: 'highlights',
    title: 'Destaques do gabinete',
    essential: false,
    applies: true,
    state: highlightCount > 0 ? 'ok' : 'attention',
    detail:
      highlightCount > 0
        ? `${highlightCount} de 6 destaques.`
        : 'Adicione até 6 destaques à página.',
    fix: { tab: 'pagina-publica', anchor: 'quality-highlights' },
  });

  // Checklist order: errors and missing items first, «não se aplica» last.
  const STATE_ORDER: Record<QualityState, number> = { error: 0, missing: 1, attention: 2, ok: 3 };
  items.sort(
    (a, b) => (a.applies ? STATE_ORDER[a.state] : 3) - (b.applies ? STATE_ORDER[b.state] : 3),
  );

  const applicable = items.filter((item) => item.applies);
  const essentials = applicable.filter((item) => item.essential);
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
