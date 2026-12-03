import { dateLabel, localDate, timeLabel } from '../../core/clinic-time';
import type {
  PatientPortalEquipmentItem,
  PortalRequestItem,
  PortalRequestStatus,
} from './online-booking-api';
import { capitalizeLabel } from './public-chrome';

export const requestStatuses = {
  Pending: { label: 'Aguarda confirmação', tone: 'warning' },
  Proposed: { label: 'Novo horário proposto', tone: 'info' },
  Accepted: { label: 'Aceite', tone: 'success' },
  Cancelled: { label: 'Cancelado', tone: 'neutral' },
  Completed: { label: 'Concluído', tone: 'neutral' },
  NoShow: { label: 'Falta registada', tone: 'neutral' },
  Expired: { label: 'Expirado', tone: 'neutral' },
} as const satisfies Record<
  PortalRequestStatus,
  { label: string; tone: 'neutral' | 'success' | 'warning' | 'danger' | 'info' }
>;

export const equipmentDemand = {
  low: 'Procura baixa · Boa altura para marcar',
  moderate: 'Procura moderada',
  high: 'Muito procurada',
  unavailable: null,
} as const satisfies Record<PatientPortalEquipmentItem['demandLevel'], string | null>;

export const equipmentDemandTone = {
  low: 'success',
  moderate: 'info',
  high: 'warning',
  unavailable: 'neutral',
} as const;

const pastStatuses = new Set<PortalRequestStatus>(['Cancelled', 'Completed', 'NoShow', 'Expired']);
export const rebookableStatuses = new Set<PortalRequestStatus>([
  'Completed',
  'Cancelled',
  'Expired',
]);

export function isProposalActiveAt(item: PortalRequestItem, now: number): boolean {
  if (!item.proposedStartsAt) return false;
  if (item.proposalExpiresAt && Date.parse(item.proposalExpiresAt) <= now) return false;
  return Date.parse(item.proposedStartsAt) >= now;
}

export function isActionableProposal(item: PortalRequestItem, now: number): boolean {
  return (
    item.status === 'Proposed' &&
    Boolean(item.proposedStartsAt) &&
    item.proposalVersion != null &&
    isProposalActiveAt(item, now)
  );
}

export function statusBadge(item: PortalRequestItem, now: number) {
  if (item.status === 'Proposed' && !isProposalActiveAt(item, now)) {
    return requestStatuses.Expired;
  }
  return requestStatuses[item.status];
}

export function displayStartsAt(item: PortalRequestItem): string {
  return item.status === 'Proposed' && item.proposedStartsAt
    ? item.proposedStartsAt
    : item.startsAt;
}

export function appointmentDate(instant: string, zone: string): string {
  return `${capitalizeLabel(dateLabel(localDate(instant, zone)))} às ${timeLabel(instant, zone)}`;
}

export function appointmentRange(item: PortalRequestItem, zone: string): string {
  const start = displayStartsAt(item);
  const end = item.status === 'Proposed' ? item.proposedEndsAt : item.endsAt;
  const base = appointmentDate(start, zone);
  return end ? `${base} – ${timeLabel(end, zone)}` : base;
}

export function groupPortalRequests(items: readonly PortalRequestItem[]): {
  upcoming: PortalRequestItem[];
  past: PortalRequestItem[];
} {
  const now = Date.now();
  const upcoming: PortalRequestItem[] = [];
  const past: PortalRequestItem[] = [];
  for (const item of items) {
    if (item.status === 'Proposed') {
      if (isProposalActiveAt(item, now)) upcoming.push(item);
      else past.push(item);
    } else if (pastStatuses.has(item.status) || Date.parse(item.startsAt) < now) {
      past.push(item);
    } else {
      upcoming.push(item);
    }
  }
  upcoming.sort((a, b) => {
    const aProposed = a.status === 'Proposed' ? 0 : 1;
    const bProposed = b.status === 'Proposed' ? 0 : 1;
    if (aProposed !== bProposed) return aProposed - bProposed;
    return Date.parse(displayStartsAt(a)) - Date.parse(displayStartsAt(b));
  });
  past.sort((a, b) => Date.parse(displayStartsAt(b)) - Date.parse(displayStartsAt(a)));
  return { upcoming, past };
}

export function uniqueIdByName(
  items: readonly { id: string; name: string }[],
  name: string,
): string | null {
  const matches = items.filter((entry) => entry.name === name);
  return matches.length === 1 ? matches[0].id : null;
}
