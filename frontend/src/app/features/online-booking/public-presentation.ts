interface PublicAddress {
  addressLine?: string | null;
  postalCode?: string | null;
  city?: string | null;
}

export function formatPublicAddress(address: PublicAddress | null | undefined): string {
  return [
    address?.addressLine?.trim(),
    [address?.postalCode?.trim(), address?.city?.trim()].filter(Boolean).join(' '),
  ]
    .filter(Boolean)
    .join(', ');
}

export function sanitizeTelHref(phone: string | null | undefined): string | null {
  const cleaned = phone?.replace(/[^\d+]/g, '') ?? '';
  return /^\+?\d+$/.test(cleaned) ? `tel:${cleaned}` : null;
}

export function safePublicBookingImageUrl(
  value: string | null | undefined,
  origin: string,
): string | null {
  if (!value) return null;
  try {
    const url = new URL(value, origin);
    if (
      url.origin !== origin ||
      (url.protocol !== 'https:' && url.protocol !== 'http:') ||
      url.username ||
      url.password ||
      !url.pathname.startsWith('/api/public/booking/')
    ) {
      return null;
    }
    return url.pathname + url.search + url.hash;
  } catch {
    return null;
  }
}
