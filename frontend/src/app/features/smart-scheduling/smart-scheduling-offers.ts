import { normalizeWhatsAppPhone } from '../agenda/whatsapp-link';
import type { Suggestion, WaitlistOfferSummary } from './smart-scheduling-api';

export const offerBadges = {
  Pending: { label: 'Oferta pendente', tone: 'info' },
  Claimed: { label: 'Vaga aceite', tone: 'success' },
  Declined: { label: 'Oferta recusada', tone: 'neutral' },
  Expired: { label: 'Oferta expirada', tone: 'warning' },
  Cancelled: { label: 'Oferta cancelada', tone: 'neutral' },
} as const;

export const emailBadges = {
  Sent: { label: 'Email enviado', tone: 'success' },
  NoEmail: { label: 'Sem email', tone: 'neutral' },
  Failed: { label: 'Falha no envio de email', tone: 'danger' },
  NotAttempted: null,
} as const;

// History supplies terminal states even when the suggestion has no active offer.
export function withOffers(
  rows: Suggestion[],
  offers: WaitlistOfferSummary[],
  vacancyId: string,
): Suggestion[] {
  const latest = new Map<string, WaitlistOfferSummary>();
  for (const offer of offers) {
    if (offer.vacancyId !== vacancyId) continue;
    const previous = latest.get(offer.waitlistEntryId);
    if (!previous || Date.parse(offer.createdAtUtc) > Date.parse(previous.createdAtUtc)) {
      latest.set(offer.waitlistEntryId, offer);
    }
  }
  return rows.map((row) => {
    const active = row.activeOffer;
    const last = latest.get(row.entryId);
    if (!active && !last) return row;
    if (active?.vacancyId !== vacancyId || active.waitlistEntryId !== row.entryId) {
      return { ...row, activeOffer: last };
    }
    if (!last || Date.parse(active.createdAtUtc) > Date.parse(last.createdAtUtc)) return row;
    if (last.id === active.id && active.status !== 'Pending') return row;
    if (last.id === active.id && last.status === 'Pending' && !last.publicToken) {
      return { ...row, activeOffer: { ...last, publicToken: active.publicToken } };
    }
    return { ...row, activeOffer: last };
  });
}

export function offerWhatsAppUrl(phone: string | null, url: string): string | null {
  const digits = normalizeWhatsAppPhone(phone);
  if (!digits) return null;
  const message = `Olá! Surgiu uma vaga no nosso gabinete. Pode consultar o horário e aceitar ou recusar a vaga em ${url}`;
  return `https://wa.me/${digits}?text=${encodeURIComponent(message)}`;
}
